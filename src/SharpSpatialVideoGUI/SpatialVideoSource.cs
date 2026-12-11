// SpatialVideoConverter
// Copyright (C) 2026 Lukas Volf
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
// SOFTWARE.

using SharpISOBMFF;
using SharpISOBMFF.Extensions;
using SharpMediaFoundationInterop.Codecs;
using SharpMediaFoundationInterop.Utils;
using SharpMediaFoundationInterop.WPF;
using SharpMP4.Readers;
using SharpMP4.Tracks;
using SharpSpatialVideo;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace SharpSpatialVideoGUI
{
    /// <summary>
    /// A spatial video opened to be played: its pictures planned once, as the converter plans them, and when each access
    /// unit is shown. Each eye is a source of its own - <see cref="Left"/> and <see cref="Right"/> - which a
    /// <see cref="StereoMediaSource"/> plays side by side: the base layer's eye decoded alone, as split writes it, and the
    /// dependent layer's out of the stream both views are rewritten into, as the side by side conversion decodes it.
    /// </summary>
    internal sealed class SpatialVideo : IDisposable
    {
        public string Path { get; }
        public MvHevcTrack Track { get; }
        public SingleLayerRewriter Rewriter { get; }

        /// <summary>When each access unit is shown, in 100 ns units, the first at 0.</summary>
        public long[] Times { get; }

        /// <summary>How long each access unit is shown, in 100 ns units.</summary>
        public long[] Durations { get; }

        /// <summary>Which eye each layer is, and how that was found out.</summary>
        public EyeOrder Eyes { get; }

        public SpatialEyeSource Left { get; }
        public SpatialEyeSource Right { get; }

        private SpatialVideo(string path)
        {
            Path = path;
            Track = MvHevcReader.Read(path, loadSamples: false);
            if (Track.LayerParameterSets.Count == 0)
                throw new NotSupportedException($"{System.IO.Path.GetFileName(path)} is not a spatial video: its HEVC has one layer.");
            Rewriter = new SingleLayerRewriter(Track);
            Rewriter.Plan();
            (Times, Durations) = ReadTimes(path);

            // which eye each layer is, as the file says it - see EyeOrder
            Eyes = EyeOrder.Of(Track);
            bool baseIsLeft = Eyes.BaseLayerIsLeftEye;
            var baseEye = new SpatialEyeSource(this, dependent: false, withAudio: baseIsLeft);
            var dependentEye = new SpatialEyeSource(this, dependent: true, withAudio: !baseIsLeft);
            Left = baseIsLeft ? baseEye : dependentEye;
            Right = baseIsLeft ? dependentEye : baseEye;
        }

        /// <summary>Opens a spatial video, its pictures planned: reads the file through once.</summary>
        public static SpatialVideo Open(string path) => new SpatialVideo(path);

        /// <summary>Both eyes, side by side, the sound the left eye's: what the player plays.</summary>
        public StereoMediaSource CreateSource() => new StereoMediaSource(Left, Right, ownsSources: false);

        /// <summary>
        /// Each access unit's time and duration, of its decode time and composition offset - Apple's offsets negative, in a
        /// version 0 'ctts', are read as such - counted from the first shown.
        /// </summary>
        private static (long[] Times, long[] Durations) ReadTimes(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var container = new Container();
            container.Read(new IsoStream(new StreamWrapper(stream)));
            using var reader = new VideoReader();
            reader.Parse(container);
            var track = reader.GetTracks().First(t => t.HandlerType == HandlerTypes.Video);
            var timings = reader.GetSampleTimings(track.TrackID);

            var times = new long[timings.Length];
            var durations = new long[timings.Length];
            for (int i = 0; i < timings.Length; i++)
            {
                times[i] = MediaUtils.ToTicks(timings[i].PTS, track.Timescale);
                durations[i] = MediaUtils.ToTicks(Math.Max(0, timings[i].Duration), track.Timescale);
            }
            long first = times.Length == 0 ? 0 : times.Min();
            for (int i = 0; i < times.Length; i++)
                times[i] -= first;
            return (times, durations);
        }

        public void Dispose()
        {
            Left.Dispose();
            Right.Dispose();
            Rewriter.Dispose();
        }
    }

    /// <summary>
    /// One eye of a spatial video, as a source the player plays and seeks in. The base layer's eye is its own pictures, with
    /// a single layer's parameter sets; the dependent layer's is the rewritten stream of both views, the base view's
    /// pictures decoded for the dependent's to predict from and let go of by <see cref="DependentViewDecoder"/>.
    /// </summary>
    internal sealed class SpatialEyeSource : MediaSourceBase
    {
        private readonly SpatialVideo _video;
        private readonly bool _dependent;
        private readonly bool _withAudio;

        // the pictures this eye decodes, in decode order, and the parameter sets they go after
        private readonly List<OutputPicture> _pictures;
        private readonly List<byte[]> _parameterSets;

        // where reading has got to; and after a seek, the time of the key frame sought to - a picture of before it, held
        // back to after the key frame by the interleave, predicts from what was not decoded, and is passed over
        private int _cursor;
        private long _from = long.MinValue;
        private bool _initial = true;

        // the key frames: the base view's random access pictures, their times, and where each is in this eye's pictures
        private readonly long[] _syncTimes;
        private readonly int[] _syncIndices;

        private FileStream _file;
        private byte[] _readBuffer;
        private readonly List<ArraySegment<byte>> _units = new List<ArraySegment<byte>>();
        private readonly object _lock = new object();

        internal SpatialEyeSource(SpatialVideo video, bool dependent, bool withAudio)
        {
            _video = video;
            _dependent = dependent;
            _withAudio = withAudio;

            var rewriter = video.Rewriter;
            _pictures = dependent ? rewriter.Pictures.ToList() : rewriter.Pictures.Where(p => p.View == 0).ToList();
            _parameterSets = dependent
                ? rewriter.BuildParameterSets(Math.Max(rewriter.MaxDpbOccupancy + 1, 8), rewriter.MaxReorder)
                : rewriter.BuildBaseViewParameterSets(video.Track.BaseParameterSets);

            var syncs = _pictures
                .Select((picture, index) => (Picture: picture, Index: index))
                .Where(p => p.Picture.View == 0 && p.Picture.SourceIsIrap)
                .Select(p => (Time: TimeOf(p.Picture), p.Index))
                .OrderBy(s => s.Time)
                .ToList();
            _syncTimes = syncs.Select(s => s.Time).ToArray();
            _syncIndices = syncs.Select(s => s.Index).ToArray();
        }

        private long TimeOf(OutputPicture picture) => _video.Times[picture.AccessUnitIndex];

        public override bool CanSeek => _syncTimes.Length > 0;

        public override long StartTime => 0;

        public override long Duration
        {
            get
            {
                var times = _video.Times;
                long end = 0;
                for (int i = 0; i < times.Length; i++)
                    end = Math.Max(end, times[i] + _video.Durations[i]);
                return end;
            }
        }

        public override Task InitializeAsync()
        {
            lock (_lock)
            {
                if (VideoInfo != null)
                    return Task.CompletedTask;

                // the picture, and the frame it is coded in - 1088 lines of a 1080 line picture - as the stream says it
                var track = _video.Track;
                var sps = _video.Rewriter.ParserContext.SeqParameterSets[0];
                // of its bits, the frames the decoder hands out - P010 of 10 - and the color its VUI says, of 709's matrix
                // and the limited range where it says none, as a decoder of 1080 lines makes it
                int bitDepth = (int)sps.BitDepthLumaMinus8 + 8;
                var vui = sps.VuiParametersPresentFlag != 0 ? sps.VuiParameters : null;
                bool described = vui != null && vui.ColourDescriptionPresentFlag != 0;
                VideoInfo = new VideoInfo
                {
                    VideoCodec = "H265",
                    OriginalWidth = track.DisplayWidth,
                    OriginalHeight = track.DisplayHeight,
                    Width = (uint)sps.PicWidthInLumaSamples,
                    Height = (uint)sps.PicHeightInLumaSamples,
                    FpsNom = track.FpsNom,
                    FpsDenom = track.FpsDenom,
                    FrameFormat = bitDepth > 8 ? VideoFrameFormat.P010 : VideoFrameFormat.NV12,
                    Color = VideoColor.FromCodes(
                        described ? (int)vui.ColourPrimaries : 2,
                        described ? (int)vui.TransferCharacteristics : 2,
                        described ? (int)vui.MatrixCoeffs : 2,
                        vui != null && vui.VideoFullRangeFlag != 0,
                        bitDepth, sceneReferred: false, track.DisplayHeight),
                };
                if (_withAudio && track.HasAudio)
                    AudioInfo = ReadAudioInfo(track);
            }
            return Task.CompletedTask;
        }

        /// <summary>
        /// The decoder, of the coded size, which it hands frames out at: the dependent view's lets the base view's pictures
        /// go.
        /// </summary>
        protected override IMediaVideoTransform CreateCustomVideoDecoder(VideoInfo info)
        {
            var options = new VideoDecoderOptions
            {
                Width = info.Width,
                Height = info.Height,
                FpsNom = info.FpsNom,
                FpsDenom = info.FpsDenom,
                OutputFormat = info.FrameFormat,
            };
            return _dependent ? new DependentViewDecoder(options) : MediaCodecs.CreateVideoDecoder(VideoCodec.H265, options);
        }

        protected override IList<ArraySegment<byte>> ReadNextVideo(out long timestamp)
        {
            lock (_lock)
            {
                timestamp = -1;
                while (_cursor < _pictures.Count)
                {
                    var picture = _pictures[_cursor++];
                    long time = TimeOf(picture);
                    if (time < _from)
                        continue;

                    _units.Clear();
                    if (_initial)
                    {
                        // the parameter sets, in front of the first picture after opening or seeking
                        _initial = false;
                        foreach (var set in _parameterSets)
                            _units.Add(new ArraySegment<byte>(set));
                    }
                    _units.Add(_dependent ? _video.Rewriter.RewriteSlice(picture) : ReadPicture(picture));

                    // the dependent stream's times say the view too, which its decoder takes back out: 2t for the base
                    // view, 2t + 1 for the dependent
                    timestamp = _dependent ? time * 2 + picture.View : time;
                    return _units;
                }
                return null;
            }
        }

        /// <summary>A base view picture as the file holds it: split writes it so, verbatim.</summary>
        private ArraySegment<byte> ReadPicture(OutputPicture picture)
        {
            _file ??= new FileStream(_video.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return MvHevcReader.ReadNalu(_file, picture.SourceOffset, picture.SourceLength, ref _readBuffer);
        }

        protected override long SeekVideoToSync(long time, bool after)
        {
            lock (_lock)
            {
                int i = Array.BinarySearch(_syncTimes, time);
                if (after)
                    i = i >= 0 ? i + 1 : ~i;
                else
                    i = i >= 0 ? i : ~i - 1;
                if (i < 0 || i >= _syncTimes.Length)
                    return -1;

                _cursor = _syncIndices[i];
                _from = _syncTimes[i];
                _initial = true;
                return _syncTimes[i];
            }
        }

        protected override void CompletedVideo()
        {
            // played to the end: from the start again, where it is played again
            lock (_lock)
            {
                _cursor = 0;
                _from = long.MinValue;
                _initial = true;
            }
            base.CompletedVideo();
        }

        #region Sound

        private IEnumerator<(ArraySegment<byte> Data, int Duration)> _audio;
        private long _audioTime;
        private readonly List<ArraySegment<byte>> _audioUnits = new List<ArraySegment<byte>>();

        private static AudioInfo ReadAudioInfo(MvHevcTrack track)
        {
            // Apple nests the elementary stream descriptor in a 'wave' box: the track is made of that
            var aac = new AACTrack(track.AudioConfig, track.AudioTimescale);
            return new AudioInfo
            {
                AudioCodec = "AAC",
                BitsPerSample = 16,
                UserData = aac.AudioSpecificConfig.ToBytes(),
                ChannelCount = aac.ChannelConfiguration == 1 ? 1u : aac.ChannelCount,
                ChannelConfiguration = aac.ChannelConfiguration,
                SampleRate = aac.SamplingRate,
            };
        }

        protected override IList<ArraySegment<byte>> ReadNextAudio() => ReadNextAudio(out _);

        protected override IList<ArraySegment<byte>> ReadNextAudio(out long timestamp)
        {
            lock (_lock)
            {
                timestamp = -1;
                if (AudioInfo == null)
                    return null;
                _audio ??= MvHevcReader.StreamAudioSamples(_video.Track).GetEnumerator();
                if (!_audio.MoveNext())
                    return null;

                var (data, duration) = _audio.Current;
                timestamp = MediaUtils.ToTicks(_audioTime, _video.Track.AudioTimescale);
                _audioTime += duration;
                _audioUnits.Clear();
                _audioUnits.Add(data);
                return _audioUnits;
            }
        }

        // where each frame of sound starts, of the track's timescale: worked out once, the first time the sound is sought
        private long[] _audioStarts;

        /// <summary>The sound from the frame at or before the time: read again from the start, up to it.</summary>
        protected override void SeekAudio(long time)
        {
            lock (_lock)
            {
                if (AudioInfo == null)
                    return;

                var track = _video.Track;
                if (_audioStarts == null)
                {
                    var starts = new List<long>();
                    long at = 0;
                    foreach (var sample in MvHevcReader.StreamAudioSamples(track))
                    {
                        starts.Add(at);
                        at += sample.Duration;
                    }
                    _audioStarts = starts.ToArray();
                }

                int frame = 0;
                while (frame + 1 < _audioStarts.Length && MediaUtils.ToTicks(_audioStarts[frame + 1], track.AudioTimescale) <= time)
                    frame++;

                _audio?.Dispose();
                _audio = MvHevcReader.StreamAudioSamples(track).GetEnumerator();
                for (int i = 0; i < frame && _audio.MoveNext(); i++) { }
                _audioTime = _audioStarts.Length > 0 ? _audioStarts[frame] : 0;
            }
        }

        #endregion

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _file?.Dispose();
                _file = null;
                _audio?.Dispose();
                _audio = null;
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// The HEVC decoder of the stream both views are rewritten into, handing out the dependent view's frames alone: the
    /// times they go in with say which view each is - 2t for the base view, 2t + 1 for the dependent - and come back out
    /// halved. The base view's are let go of; they were decoded only to be predicted from. Of the decoder the system has,
    /// as <see cref="MediaCodecs"/> makes it, and of the GPU where that one is.
    /// </summary>
    internal sealed class DependentViewDecoder : IGpuVideoTransform
    {
        private readonly IMediaVideoTransform _decoder;
        private readonly IGpuVideoTransform _gpu;

        public DependentViewDecoder(VideoDecoderOptions options)
        {
            _decoder = MediaCodecs.CreateVideoDecoder(VideoCodec.H265, options);
            _gpu = _decoder as IGpuVideoTransform;
        }

        public bool ProcessOutput(ref byte[] buffer, out uint length, out long timestamp)
        {
            while (_decoder.ProcessOutput(ref buffer, out length, out timestamp))
            {
                if ((timestamp & 1) != 0)
                {
                    timestamp >>= 1;
                    return true;
                }
            }
            return false;
        }

        public bool ProcessOutput(out DecodedFrame frame, out long timestamp)
        {
            if (_gpu == null)
                throw new NotSupportedException("The decoder of this system decodes on the CPU alone.");
            while (_gpu.ProcessOutput(out frame, out timestamp))
            {
                if ((timestamp & 1) != 0)
                {
                    timestamp >>= 1;
                    return true;
                }
                frame.Dispose();
            }
            return false;
        }

        public IntPtr GpuDevice
        {
            get => _gpu?.GpuDevice ?? IntPtr.Zero;
            set
            {
                if (_gpu != null)
                    _gpu.GpuDevice = value;
            }
        }

        public bool UsesDevice => _gpu?.UsesDevice ?? false;
        public bool ProvidesSamples => _gpu?.ProvidesSamples ?? false;

        public uint OutputSize => _decoder.OutputSize;
        public Guid OutputFormat => _decoder.OutputFormat;
        public Guid InputFormat => _decoder.InputFormat;
        public uint OriginalWidth => _decoder.OriginalWidth;
        public uint OriginalHeight => _decoder.OriginalHeight;
        public uint Width => _decoder.Width;
        public uint Height => _decoder.Height;

        public void Initialize() => _decoder.Initialize();
        public bool ProcessInput(byte[] data, long timestamp) => _decoder.ProcessInput(data, timestamp);
        public bool ProcessInput(ReadOnlySpan<byte> data, long timestamp) => _decoder.ProcessInput(data, timestamp);
        public bool ProcessOutput(ref byte[] buffer, out uint length) => _decoder.ProcessOutput(ref buffer, out length);
        public bool Drain() => _decoder.Drain();
        public void Flush() => _decoder.Flush();
        public void BeginDrain() => _decoder.BeginDrain();
        public void EndDrain() => _decoder.EndDrain();
        public void Dispose() => _decoder.Dispose();
    }
}
