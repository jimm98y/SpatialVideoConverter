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

using SharpMediaFoundationInterop.Codecs;
using SharpMediaFoundationInterop.WPF;
using SharpSpatialVideo;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SharpSpatialVideoGUI
{
    /// <summary>
    /// A spatial video opened to be played: the library's <see cref="SpatialVideo"/>, and a source of each eye -
    /// <see cref="Left"/> and <see cref="Right"/> - which a <see cref="StereoMediaSource"/> plays side by side. The sound
    /// goes with the left eye.
    /// </summary>
    internal sealed class SpatialPlayback : IDisposable
    {
        public SpatialVideo Video { get; }
        public SpatialEyeSource Left { get; }
        public SpatialEyeSource Right { get; }

        private SpatialPlayback(string path)
        {
            Video = SpatialVideo.Open(path);
            Left = new SpatialEyeSource(Video, Video.Left, withAudio: true);
            Right = new SpatialEyeSource(Video, Video.Right, withAudio: false);
        }

        /// <summary>Opens a spatial video, its pictures planned: reads the file through once.</summary>
        public static SpatialPlayback Open(string path) => new SpatialPlayback(path);

        /// <summary>Both eyes, side by side, the sound the left eye's: what the player plays.</summary>
        public StereoMediaSource CreateSource() => new StereoMediaSource(Left, Right, ownsSources: false);

        public void Dispose()
        {
            Left.Dispose();
            Right.Dispose();
            Video.Dispose();
        }
    }

    /// <summary>
    /// One eye of a spatial video, as a source the player plays and seeks in. The base layer's eye is its own pictures; the
    /// dependent layer's is the stream of both views, the base view's pictures decoded for the dependent's to predict from
    /// and let go of by <see cref="DependentViewDecoder"/>.
    /// </summary>
    internal sealed class SpatialEyeSource : MediaSourceBase
    {
        private readonly SpatialVideo _video;
        private readonly SpatialEye _eye;
        private readonly bool _withAudio;
        private readonly IReadOnlyList<SpatialPicture> _pictures;

        // where reading has got to; and after a seek, the time of the key frame sought to - a picture of before it, held
        // back to after the key frame by the interleave, predicts from what was not decoded, and is passed over
        private int _cursor;
        private long _from = long.MinValue;
        private bool _initial = true;

        // the key frames: their times, and where each is in this eye's pictures
        private readonly long[] _syncTimes;
        private readonly int[] _syncIndices;

        private readonly List<ArraySegment<byte>> _units = new List<ArraySegment<byte>>();
        private readonly object _lock = new object();

        internal SpatialEyeSource(SpatialVideo video, SpatialEye eye, bool withAudio)
        {
            _video = video;
            _eye = eye;
            _withAudio = withAudio;
            _pictures = eye.Pictures;

            var syncs = _pictures
                .Select((picture, index) => (Picture: picture, Index: index))
                .Where(p => p.Picture.IsKeyFrame)
                .Select(p => (p.Picture.Time, p.Index))
                .OrderBy(s => s.Time)
                .ToList();
            _syncTimes = syncs.Select(s => s.Time).ToArray();
            _syncIndices = syncs.Select(s => s.Index).ToArray();
        }

        public override bool CanSeek => _syncTimes.Length > 0;

        public override long StartTime => 0;

        public override long Duration => _video.Duration;

        public override Task InitializeAsync()
        {
            lock (_lock)
            {
                if (VideoInfo != null)
                    return Task.CompletedTask;

                // the picture, and the frame it is coded in - 1088 lines of a 1080 line picture - as the stream says it; of
                // its bits, the frames the decoder hands out - P010 of 10 - and the color its VUI says, of 709's matrix and
                // the limited range where it says none, as a decoder of 1080 lines makes it
                var format = _video.Format;
                VideoInfo = new VideoInfo
                {
                    VideoCodec = "H265",
                    OriginalWidth = (uint)format.DisplayWidth,
                    OriginalHeight = (uint)format.DisplayHeight,
                    Width = (uint)format.Width,
                    Height = (uint)format.Height,
                    FpsNom = format.FpsNom,
                    FpsDenom = format.FpsDenom,
                    FrameFormat = format.BitDepth > 8 ? VideoFrameFormat.P010 : VideoFrameFormat.NV12,
                    Color = VideoColor.FromCodes(format.ColourPrimaries, format.TransferCharacteristics, format.MatrixCoefficients,
                        format.FullRange, format.BitDepth, sceneReferred: false, (uint)format.DisplayHeight),
                };

                var audio = _video.Audio;
                if (_withAudio && audio != null)
                {
                    AudioInfo = new AudioInfo
                    {
                        AudioCodec = "AAC",
                        BitsPerSample = 16,
                        UserData = audio.AudioSpecificConfig.ToArray(),
                        ChannelCount = audio.ChannelConfiguration == 1 ? 1u : audio.ChannelCount,
                        ChannelConfiguration = audio.ChannelConfiguration,
                        SampleRate = audio.SampleRate,
                    };
                }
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
            return _eye.IsBaseLayer ? MediaCodecs.CreateVideoDecoder(VideoCodec.H265, options) : new DependentViewDecoder(options);
        }

        protected override IList<ArraySegment<byte>> ReadNextVideo(out long timestamp)
        {
            lock (_lock)
            {
                timestamp = -1;
                while (_cursor < _pictures.Count)
                {
                    int index = _cursor++;
                    var picture = _pictures[index];
                    if (picture.Time < _from)
                        continue;

                    _units.Clear();
                    if (_initial)
                    {
                        // the parameter sets, in front of the first picture after opening or seeking
                        _initial = false;
                        foreach (var set in _eye.ParameterSets)
                            _units.Add(new ArraySegment<byte>(set));
                    }
                    _units.Add(_eye.ReadPicture(index));

                    // the dependent stream's times say the view too, which its decoder takes back out: 2t for the base
                    // view, 2t + 1 for the dependent
                    timestamp = _eye.IsBaseLayer ? picture.Time : picture.Time * 2 + picture.View;
                    return _units;
                }
                return null;
            }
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

        private IEnumerator<(ArraySegment<byte> Data, long Time, long Duration)> _audio;
        private readonly List<ArraySegment<byte>> _audioUnits = new List<ArraySegment<byte>>();

        // when each frame of sound starts: worked out once, the first time the sound is sought
        private long[] _audioStarts;

        protected override IList<ArraySegment<byte>> ReadNextAudio() => ReadNextAudio(out _);

        protected override IList<ArraySegment<byte>> ReadNextAudio(out long timestamp)
        {
            lock (_lock)
            {
                timestamp = -1;
                if (AudioInfo == null)
                    return null;
                _audio ??= _video.ReadAudio().GetEnumerator();
                if (!_audio.MoveNext())
                    return null;

                var (data, time, _) = _audio.Current;
                timestamp = time;
                _audioUnits.Clear();
                _audioUnits.Add(data);
                return _audioUnits;
            }
        }

        /// <summary>The sound from the frame at or before the time: read again from the start, up to it.</summary>
        protected override void SeekAudio(long time)
        {
            lock (_lock)
            {
                if (AudioInfo == null)
                    return;

                _audioStarts ??= _video.ReadAudio().Select(frame => frame.Time).ToArray();

                int frame = 0;
                while (frame + 1 < _audioStarts.Length && _audioStarts[frame + 1] <= time)
                    frame++;

                _audio?.Dispose();
                _audio = _video.ReadAudio().GetEnumerator();
                for (int i = 0; i < frame && _audio.MoveNext(); i++) { }
            }
        }

        #endregion

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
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
