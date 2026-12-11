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
using SharpMP4.Readers;
using SharpMP4.Tracks;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SharpSpatialVideo
{
    /// <summary>
    /// A spatial video opened to be played: each eye's pictures, ready for an ordinary HEVC decoder, and the sound. The
    /// file is read through once, to plan the pictures, as the converter plans them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The base layer's eye is its own pictures, as the file holds them, after a single layer's parameter sets. The
    /// dependent layer's eye is a stream both views are rewritten into: its decoder decodes the base view's pictures too,
    /// to predict the dependent view's from, and only the dependent view's are that eye's. See
    /// <see cref="SpatialPicture.View"/>.
    /// </para>
    /// <para>
    /// The two eyes may be read on two threads, and the sound on a third; one eye is read on one thread at a time.
    /// </para>
    /// </remarks>
    public sealed class SpatialVideo : IDisposable
    {
        private readonly MvHevcTrack _track;
        private readonly EyeOrder _eyes;
        private readonly long[] _times;

        internal SingleLayerRewriter Rewriter { get; }

        private SpatialVideo(string path)
        {
            Path = path;
            _track = MvHevcReader.Read(path, loadSamples: false);
            if (_track.LayerParameterSets.Count == 0)
                throw new NotSupportedException($"{System.IO.Path.GetFileName(path)} is not a spatial video: its HEVC has one layer.");
            Rewriter = new SingleLayerRewriter(_track);
            Rewriter.Plan();

            long[] durations;
            (_times, durations) = ReadTimes(path);
            long end = 0;
            for (int i = 0; i < _times.Length; i++)
                end = Math.Max(end, _times[i] + durations[i]);
            Duration = end;

            _eyes = EyeOrder.Of(_track);
            Format = ReadFormat();
            Audio = _track.HasAudio ? ReadAudioFormat() : null;

            var baseEye = new SpatialEye(this, dependent: false);
            var dependentEye = new SpatialEye(this, dependent: true);
            Left = _eyes.BaseLayerIsLeftEye ? baseEye : dependentEye;
            Right = _eyes.BaseLayerIsLeftEye ? dependentEye : baseEye;
        }

        /// <summary>Opens a spatial video and plans its pictures: reads the file through once.</summary>
        /// <exception cref="NotSupportedException">The file's HEVC has one layer: it is not a spatial video.</exception>
        public static SpatialVideo Open(string path) => new SpatialVideo(path);

        /// <summary>The file.</summary>
        public string Path { get; }

        /// <summary>The pictures' size, rate, bits and color.</summary>
        public SpatialVideoFormat Format { get; }

        /// <summary>The sound's format; null where the video has none.</summary>
        public SpatialAudioFormat Audio { get; }

        /// <summary>The left eye.</summary>
        public SpatialEye Left { get; }

        /// <summary>The right eye.</summary>
        public SpatialEye Right { get; }

        /// <summary>Whether the base layer holds the left eye; the dependent layer holds the other.</summary>
        public bool BaseLayerIsLeftEye => _eyes.BaseLayerIsLeftEye;

        /// <summary>How the file said which layer holds which eye.</summary>
        public EyeOrderSource EyeOrderSource => _eyes.Source;

        /// <summary>What the file says of its eyes, in words, for a log.</summary>
        public string EyeOrderDetail => _eyes.Detail;

        /// <summary>How many frames there are: pairs of pictures, one an eye.</summary>
        public int FrameCount => _times.Length;

        /// <summary>How long the video is, in 100 ns units.</summary>
        public long Duration { get; }

        /// <summary>
        /// The sound, frame by frame, from the start: each frame's AAC data, valid until the next is read, and its time and
        /// duration in 100 ns units. Nothing where the video has no sound.
        /// </summary>
        public IEnumerable<(ArraySegment<byte> Data, long Time, long Duration)> ReadAudio()
        {
            if (Audio == null)
                yield break;
            long at = 0;
            uint timescale = _track.AudioTimescale;
            foreach (var (data, duration) in MvHevcReader.StreamAudioSamples(_track))
            {
                yield return (data, ToTicks(at, timescale), ToTicks(at + duration, timescale) - ToTicks(at, timescale));
                at += duration;
            }
        }

        internal long TimeOf(OutputPicture picture) => _times[picture.AccessUnitIndex];

        internal IEnumerable<byte[]> BaseParameterSets => _track.BaseParameterSets;

        private SpatialVideoFormat ReadFormat()
        {
            var sps = Rewriter.ParserContext.SeqParameterSets[0];
            var vui = sps.VuiParametersPresentFlag != 0 ? sps.VuiParameters : null;
            bool described = vui != null && vui.ColourDescriptionPresentFlag != 0;
            return new SpatialVideoFormat(
                (int)sps.PicWidthInLumaSamples, (int)sps.PicHeightInLumaSamples,
                (int)_track.DisplayWidth, (int)_track.DisplayHeight,
                _track.FpsNom, _track.FpsDenom,
                (int)sps.BitDepthLumaMinus8 + 8,
                described ? (int)vui.ColourPrimaries : 2,
                described ? (int)vui.TransferCharacteristics : 2,
                described ? (int)vui.MatrixCoeffs : 2,
                vui != null && vui.VideoFullRangeFlag != 0);
        }

        private SpatialAudioFormat ReadAudioFormat()
        {
            // Apple nests the elementary stream descriptor in a 'wave' box: the track is made of that
            var aac = new AACTrack(_track.AudioConfig, _track.AudioTimescale);
            return new SpatialAudioFormat(aac.AudioSpecificConfig.ToBytes(), aac.ChannelCount, aac.ChannelConfiguration, aac.SamplingRate);
        }

        /// <summary>
        /// Each access unit's time and duration, of its decode time and composition offset - Apple's offsets negative, in a
        /// version 0 'ctts', are read as such - counted from the first shown, in 100 ns units.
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
                times[i] = ToTicks(timings[i].PTS, track.Timescale);
                durations[i] = ToTicks(Math.Max(0, timings[i].Duration), track.Timescale);
            }
            long first = times.Length == 0 ? 0 : times.Min();
            for (int i = 0; i < times.Length; i++)
                times[i] -= first;
            return (times, durations);
        }

        /// <summary>A time of a timescale in 100 ns units: whole periods and the rest apart, so nothing overflows.</summary>
        private static long ToTicks(long time, long timescale)
        {
            const long TicksPerSecond = 10_000_000;
            return time / timescale * TicksPerSecond + time % timescale * TicksPerSecond / timescale;
        }

        public void Dispose()
        {
            Left.Dispose();
            Right.Dispose();
            Rewriter.Dispose();
        }
    }

    /// <summary>
    /// One eye of a spatial video: the parameter sets and pictures an ordinary HEVC decoder decodes it from, in decode
    /// order. Read on one thread at a time.
    /// </summary>
    public sealed class SpatialEye
    {
        private readonly SpatialVideo _video;
        private readonly List<OutputPicture> _source;
        private FileStream _file;
        private byte[] _buffer;

        internal SpatialEye(SpatialVideo video, bool dependent)
        {
            _video = video;
            IsBaseLayer = !dependent;

            var rewriter = video.Rewriter;
            _source = dependent ? rewriter.Pictures.ToList() : rewriter.Pictures.Where(p => p.View == 0).ToList();
            ParameterSets = dependent
                ? rewriter.BuildParameterSets(Math.Max(rewriter.MaxDpbOccupancy + 1, 8), rewriter.MaxReorder)
                : rewriter.BuildBaseViewParameterSets(video.BaseParameterSets);
            Pictures = _source
                .Select(p => new SpatialPicture(video.TimeOf(p), p.View, p.View == 0 && p.SourceIsIrap))
                .ToList();
        }

        /// <summary>
        /// Whether this is the base layer's eye: its pictures are the file's own. The other eye is the dependent layer's,
        /// decoded from a stream of both views.
        /// </summary>
        public bool IsBaseLayer { get; }

        /// <summary>The parameter sets, each a NAL unit without a start code, to go in front of the first picture decoded.</summary>
        public IReadOnlyList<byte[]> ParameterSets { get; }

        /// <summary>The pictures to decode, in decode order.</summary>
        public IReadOnlyList<SpatialPicture> Pictures { get; }

        /// <summary>
        /// A picture's coded slice: one NAL unit, without a start code, valid until the next picture of this eye is read.
        /// </summary>
        public ArraySegment<byte> ReadPicture(int index)
        {
            var picture = _source[index];
            if (!IsBaseLayer)
                return _video.Rewriter.RewriteSlice(picture);

            _file ??= new FileStream(_video.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return MvHevcReader.ReadNalu(_file, picture.SourceOffset, picture.SourceLength, ref _buffer);
        }

        internal void Dispose()
        {
            _file?.Dispose();
            _file = null;
        }
    }

    /// <summary>One picture of an eye's stream.</summary>
    public readonly struct SpatialPicture
    {
        internal SpatialPicture(long time, int view, bool isKeyFrame)
        {
            Time = time;
            View = view;
            IsKeyFrame = isKeyFrame;
        }

        /// <summary>When the frame it is of is shown, in 100 ns units from the first.</summary>
        public long Time { get; }

        /// <summary>
        /// 0 for the base view, 1 for the dependent view. The base layer's eye has the base view's alone. The dependent
        /// layer's eye has both, and its decoder hands out both: the base view's pictures are only there to be predicted
        /// from, and are not that eye's frames.
        /// </summary>
        public int View { get; }

        /// <summary>Whether decoding can start here: the base view's random access pictures.</summary>
        public bool IsKeyFrame { get; }
    }

    /// <summary>The pictures' size, rate, bits and color.</summary>
    public sealed class SpatialVideoFormat
    {
        internal SpatialVideoFormat(int width, int height, int displayWidth, int displayHeight, uint fpsNom, uint fpsDenom,
            int bitDepth, int colourPrimaries, int transferCharacteristics, int matrixCoefficients, bool fullRange)
        {
            Width = width;
            Height = height;
            DisplayWidth = displayWidth;
            DisplayHeight = displayHeight;
            FpsNom = fpsNom;
            FpsDenom = fpsDenom;
            BitDepth = bitDepth;
            ColourPrimaries = colourPrimaries;
            TransferCharacteristics = transferCharacteristics;
            MatrixCoefficients = matrixCoefficients;
            FullRange = fullRange;
        }

        /// <summary>The coded width, of the stream's parameter sets: what a decoder hands out.</summary>
        public int Width { get; }

        /// <summary>The coded height - 1088 lines of a 1080 line picture.</summary>
        public int Height { get; }

        /// <summary>The width shown.</summary>
        public int DisplayWidth { get; }

        /// <summary>The height shown.</summary>
        public int DisplayHeight { get; }

        /// <summary>The frame rate's numerator.</summary>
        public uint FpsNom { get; }

        /// <summary>The frame rate's denominator.</summary>
        public uint FpsDenom { get; }

        /// <summary>The bits a sample: 8, or 10.</summary>
        public int BitDepth { get; }

        /// <summary>The color primaries, as ITU-T H.273 numbers them; 2, unspecified, where the stream says nothing.</summary>
        public int ColourPrimaries { get; }

        /// <summary>The transfer characteristics, as ITU-T H.273 numbers them; 2 where the stream says nothing.</summary>
        public int TransferCharacteristics { get; }

        /// <summary>The matrix coefficients, as ITU-T H.273 numbers them; 2 where the stream says nothing.</summary>
        public int MatrixCoefficients { get; }

        /// <summary>Whether the samples are of the full range; limited where the stream says nothing.</summary>
        public bool FullRange { get; }
    }

    /// <summary>The sound's format: AAC.</summary>
    public sealed class SpatialAudioFormat
    {
        internal SpatialAudioFormat(byte[] audioSpecificConfig, uint channelCount, int channelConfiguration, uint sampleRate)
        {
            AudioSpecificConfig = audioSpecificConfig;
            ChannelCount = channelCount;
            ChannelConfiguration = channelConfiguration;
            SampleRate = sampleRate;
        }

        /// <summary>The AAC AudioSpecificConfig, as a decoder takes it.</summary>
        public IReadOnlyList<byte> AudioSpecificConfig { get; }

        /// <summary>How many channels there are.</summary>
        public uint ChannelCount { get; }

        /// <summary>The AAC channel configuration.</summary>
        public int ChannelConfiguration { get; }

        /// <summary>The samples a second.</summary>
        public uint SampleRate { get; }
    }
}
