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
using System;
using System.Collections.Generic;
using System.IO;

namespace SharpSpatialVideo
{
    /// <summary>What a command did, line by line, and how it ended: 0 done, 2 nothing written.</summary>
    public sealed class CommandResult
    {
        private readonly List<string> _lines = new List<string>();

        internal CommandResult() { }

        /// <summary>What the command did, a line each.</summary>
        public IReadOnlyList<string> Lines => _lines;

        /// <summary>0 when the command wrote what it was asked to, 2 when it wrote nothing.</summary>
        public int ExitCode { get; internal set; }

        internal void Add(string line) => _lines.Add(line);

        public override string ToString() => string.Join(Environment.NewLine, Lines);
    }

    /// <summary>How <see cref="SpatialVideoCommands.Sbs"/> encodes.</summary>
    public sealed class SbsOptions
    {
        public uint Bitrate { get; set; } = 30_000_000;

        /// <summary>The most frames converted: all of them by default.</summary>
        public int Frames { get; set; } = int.MaxValue;

        /// <summary>The rate control - see <see cref="EncoderRateControl"/>; null for the converter's own.</summary>
        public string RateControl { get; set; }
    }

    /// <summary>How <see cref="SpatialVideoCommands.Sbs2Mv"/> decodes and encodes.</summary>
    public sealed class Sbs2MvOptions
    {
        public uint Bitrate { get; set; } = 40_000_000;

        /// <summary>The most frames converted: all of them by default.</summary>
        public int Frames { get; set; } = int.MaxValue;

        /// <summary>The rate control - see <see cref="EncoderRateControl"/>; null for the converter's own.</summary>
        public string RateControl { get; set; }

        /// <summary>The encoders' worker threads; 0 for theirs.</summary>
        public uint EncoderThreads { get; set; }

        /// <summary>The decoder's worker threads; 0 for its.</summary>
        public uint DecoderThreads { get; set; }

        /// <summary>A spatial video to take how the stereo pair is described from; null for the built in one.</summary>
        public string TemplatePath { get; set; }

        /// <summary>Writes each view's coded stream out beside the result as well.</summary>
        public bool DumpViews { get; set; }

        /// <summary>Reports the memory the conversion took.</summary>
        public bool ReportMemory { get; set; }
    }

    /// <summary>
    /// Converts Apple spatial video (MV-HEVC) to and from the two shapes an ordinary tool can
    /// handle: one file per eye, or one file with the eyes side by side.
    ///
    ///   split    spatial video out to one file per eye, without decoding a single picture
    ///   mvmux    the two eyes back into spatial video, equally untouched
    ///   sbs      spatial video out to a side by side file, which has to be re-encoded
    ///   sbs2mv   a side by side file back into spatial video, likewise
    ///
    /// The lossless pair is exact: what comes back out of mvmux is what went into split, byte for
    /// byte. The side by side pair is not, and cannot be - the two eyes share one picture there,
    /// so both directions decode and encode. The command line and the GUI both run these.
    /// </summary>
    public static class SpatialVideoCommands
    {
        /// <summary>Where split writes by default: beside the spatial video.</summary>
        public static string DefaultSplitFolder(string path) => Path.GetDirectoryName(Path.GetFullPath(path));

        /// <summary>Where sbs writes by default: beside the spatial video, as name_sbs.mp4.</summary>
        public static string DefaultSbsPath(string path) =>
            Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFileNameWithoutExtension(path) + "_sbs.mp4");

        /// <summary>Where an eye order was found out, in a few words.</summary>
        private static string Said(EyeOrder eyes) => eyes.Source switch
        {
            EyeOrderSource.Sei => "as the SEI says",
            EyeOrderSource.StereoViewBox => "as the stri box says",
            _ => "nothing in the file says: as Apple's recordings have it",
        };

        /// <summary>
        /// Makes the folder an output goes in, if it is not there. The file is only opened once the
        /// work is under way, and a long conversion should not fall over for want of a folder.
        /// </summary>
        private static void CreateFolderOf(string outputPath)
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
        }

        /// <summary>
        /// What the stereo pair is described with: built in, unless a spatial video is named to take
        /// it from instead - say one from a camera that writes it differently. See
        /// <see cref="MultiviewTemplate"/>.
        /// </summary>
        private static List<byte[]> Template(string templatePath) =>
            templatePath == null ? null : MultiviewTemplate.ParameterSets(templatePath);

        /// <summary>One MP4 per eye, without decoding - see <see cref="EyeSplitter"/>.</summary>
        public static CommandResult Split(string path, string outDir = null)
        {
            var report = new CommandResult();
            outDir ??= DefaultSplitFolder(path);

            // which eye each layer is, as the file says it - see EyeOrder
            var eyes = EyeOrder.Of(MvHevcReader.Read(path, loadSamples: false));
            var result = EyeSplitter.Write(path, outDir, eyes.BaseLayerIsLeftEye);

            report.Add($"  eyes: {eyes.Detail}");
            report.Add($"  base layer the {result.BaseEye} eye, dependent the {result.DependentEye} ({Said(eyes)})");
            report.Add($"  wrote {result.BasePath} ({result.BasePictures} pictures, base view verbatim)");
            report.Add($"  wrote {result.DependentPath} ({result.DependentPictures} pictures, " +
                $"{result.DependentPictures - result.BasePictures} of them reference-only)");
            return report;
        }

        /// <summary>
        /// The reverse of split: one ordinary HEVC file per eye in, one spatial video out, without
        /// touching a pixel.
        /// </summary>
        public static CommandResult MvMux(string leftPath, string rightPath, string outputPath, string templatePath = null)
        {
            var report = new CommandResult();
            CreateFolderOf(outputPath);

            // A pair that came from the split carries what the split had to rewrite, in the
            // dependent view's file, and goes back together exactly - whichever eye that is. Any
            // other pair - two eyes out of an editor, say - is built into a new spatial video
            // instead, each eye in the layer the template's SEI gives it.
            string dependentPath = SpatialVideoRebuilder.CanRebuild(leftPath) ? leftPath
                : SpatialVideoRebuilder.CanRebuild(rightPath) ? rightPath
                : null;
            bool fromSplit = dependentPath != null;
            string basePath = dependentPath == leftPath ? rightPath : leftPath;

            var result = fromSplit
                ? SpatialVideoRebuilder.Write(basePath, dependentPath, outputPath, new StereoMetadata())
                : LeftRightTranscoder.Write(leftPath, rightPath, outputPath, new StereoMetadata(), Template(templatePath));

            report.Add(fromSplit
                ? "  put back from what the split carried, so this is the file it was split from"
                : $"  built from two single view files, the {result.Eyes.BaseEye} eye in the base layer ({Said(result.Eyes)})");

            report.Add($"  wrote {result.Path}: {result.AccessUnits} access units, " +
                $"{result.Bytes / (1024 * 1024)} MB");
            return report;
        }

        /// <summary>
        /// Whether this system has the HEVC codecs sbs and sbs2mv decode and encode with, as SharpMediaFoundationInterop's
        /// MediaCodecs finds them: Media Foundation's on Windows 10 1809 or later, VideoToolbox's on macOS 11 or later,
        /// GStreamer's on Linux.
        /// split and mvmux need none, and run anywhere.
        /// </summary>
        public static bool CanTranscode => MediaCodecs.CanDecode(VideoCodec.H265) && MediaCodecs.CanEncode(VideoCodec.H265);

        private const string NoCodec =
            " decodes and encodes HEVC - with Media Foundation on Windows 10 1809 or later, VideoToolbox on macOS 11 or " +
            "later, GStreamer on Linux: there is no codec for it on this system. split and mvmux need none.";

        /// <summary>Decodes both views, composes them side by side and re-encodes to one MP4.</summary>
        public static CommandResult Sbs(string path, string outPath = null, SbsOptions options = null)
        {
            if (!CanTranscode)
                throw new NotSupportedException("sbs" + NoCodec);

            var report = new CommandResult();
            options ??= new SbsOptions();
            outPath ??= DefaultSbsPath(path);

            // Only the index is read: the rewriter reads each picture out of the file as it is
            // decoded, so a recording of any length costs the same.
            var track = MvHevcReader.Read(path, loadSamples: false);
            using var rewriter = new SingleLayerRewriter(track);
            rewriter.Plan();

            var converter = new SbsConverter(track, rewriter);
            if (options.RateControl != null)
                converter.RateControl = options.RateControl;
            CreateFolderOf(outPath);
            var eyes = EyeOrder.Of(track);
            report.Add($"  base layer the {eyes.BaseEye} eye ({Said(eyes)})");
            converter.Convert(outPath, options.Bitrate, eyes.BaseLayerIsLeftEye, options.Frames);

            report.Add($"  wrote {outPath}: {converter.FramesWritten} frames at " +
                $"{track.DisplayWidth * 2}x{track.DisplayHeight}, rate control {converter.RateControl}, " +
                $"{converter.AudioSamplesWritten} audio samples");
            report.ExitCode = converter.FramesWritten > 0 ? 0 : 2;
            return report;
        }

        /// <summary>
        /// Side by side in, spatial video out, with the two views coded independently.
        /// </summary>
        public static CommandResult Sbs2Mv(string sourcePath, string stem, Sbs2MvOptions options = null)
        {
            if (!CanTranscode)
                throw new NotSupportedException("sbs2mv" + NoCodec);

            var report = new CommandResult();
            options ??= new Sbs2MvOptions();
            CreateFolderOf(stem);

            var converter = new SbsToMultiview(Template(options.TemplatePath))
            {
                DumpViews = options.DumpViews,
                ReportMemory = options.ReportMemory,
            };
            if (options.EncoderThreads > 0)
                converter.EncoderThreads = options.EncoderThreads;
            if (options.DecoderThreads > 0)
                converter.DecoderThreads = options.DecoderThreads;
            if (options.RateControl != null)
                converter.RateControl = options.RateControl;

            var results = converter.Write(sourcePath, stem, options.Bitrate, options.Frames);

            foreach (var result in results)
                report.Add($"  wrote {result.Path}: {result.AccessUnits} access units, " +
                    $"{result.Bytes / (1024 * 1024)} MB " +
                    $"(base {result.BaseBytes / 1024} KB, dependent {result.DependentBytes / 1024} KB, " +
                    $"dependent is {100.0 * result.DependentBytes / Math.Max(1, result.BaseBytes):F0}% of base)");
            return report;
        }
    }
}
