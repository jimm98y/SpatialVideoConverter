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

using SharpSpatialVideo;
using System;
using System.Linq;

namespace SpatialVideoConverterCLI
{
    /// <summary>
    /// The command line of the converter: each command's arguments read into the library's
    /// <see cref="SpatialVideoCommands"/>, and what it did printed.
    ///
    ///   split    spatial video out to one file per eye, without decoding a single picture
    ///   mvmux    the two eyes back into spatial video, equally untouched
    ///   sbs      spatial video out to a side by side file, which has to be re-encoded
    ///   sbs2mv   a side by side file back into spatial video, likewise
    /// </summary>
    internal static class Program
    {
        private const string Name = "SpatialVideoConverterCLI";

        private static int Main(string[] args)
        {
            if (args.Length < 1)
            {
                Console.WriteLine("Usage:");
                Console.WriteLine($"  {Name} split  <spatial.mov> [outDir]");
                Console.WriteLine("        one MP4 per eye, without decoding");
                Console.WriteLine($"  {Name} mvmux  <left.mp4> <right.mp4> <out.mov> [template=spatial.MOV]");
                Console.WriteLine("        the two eyes back into spatial video, without decoding");
                Console.WriteLine($"  {Name} sbs    <spatial.mov> [out.mp4] [bitrate] [frames] [rc=qp:22]");
                Console.WriteLine("        one side by side MP4, re-encoded");
                Console.WriteLine($"  {Name} sbs2mv <sbs.mp4> <out-stem> [bitrate] [frames] [rc=qp:26] [template=spatial.MOV]");
                Console.WriteLine("        a side by side MP4 back into spatial video, re-encoded");
                return 1;
            }

            try
            {
                switch (args[0].ToLowerInvariant())
                {
                    case "split":
                        return Split(args);

                    case "mvmux":
                        return MvMux(args);

                    case "sbs":
                        return Sbs(args);

                    case "sbs2mv":
                        return Sbs2Mv(args);

                    default:
                        Console.Error.WriteLine($"Unknown command '{args[0]}'.");
                        return 1;
                }
            }
            catch (NotSupportedException unsupported)
            {
                // A file this cannot handle, which is said plainly; anything else is a fault, and
                // keeps its stack trace.
                Console.Error.WriteLine(unsupported.Message);
                return 3;
            }
        }

        /// <summary>The value of a "name=value" argument; null where there is none.</summary>
        private static string Named(string[] args, string name)
        {
            var named = args.FirstOrDefault(a => a.StartsWith(name + "="));
            return named?.Substring(name.Length + 1);
        }

        private static int Print(CommandResult result)
        {
            foreach (string line in result.Lines)
                Console.WriteLine(line);
            return result.ExitCode;
        }

        /// <summary>One MP4 per eye - see <see cref="SpatialVideoCommands.Split"/>.</summary>
        private static int Split(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine($"Usage: {Name} split <spatial.mov> [outDir]");
                return 1;
            }
            return Print(SpatialVideoCommands.Split(args[1], args.Length > 2 ? args[2] : null));
        }

        /// <summary>The reverse of split, without touching a pixel.</summary>
        private static int MvMux(string[] args)
        {
            if (args.Length < 4)
            {
                Console.Error.WriteLine($"Usage: {Name} mvmux <left.mp4> <right.mp4> <out.mov> [template=spatial.MOV]");
                return 1;
            }
            return Print(SpatialVideoCommands.MvMux(args[1], args[2], args[3], Named(args, "template")));
        }

        /// <summary>Decodes both views, composes them side by side and re-encodes to one MP4.</summary>
        private static int Sbs(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine($"Usage: {Name} sbs <spatial.mov> [out.mp4] [bitrate] [frames] [rc=qp:22]");
                return 1;
            }

            SharpMediaFoundationInterop.Log.SinkError = (m, ex) => Console.WriteLine($"  [mf error] {m}");
            var options = new SbsOptions { RateControl = Named(args, "rc") };
            if (args.Length > 3)
                options.Bitrate = uint.Parse(args[3]);
            if (args.Length > 4)
                options.Frames = int.Parse(args[4]);
            return Print(SpatialVideoCommands.Sbs(args[1], args.Length > 2 ? args[2] : null, options));
        }

        /// <summary>Side by side in, spatial video out, with the two views coded independently.</summary>
        private static int Sbs2Mv(string[] args)
        {
            if (args.Length < 3)
            {
                Console.Error.WriteLine($"Usage: {Name} sbs2mv <sbs.mp4> <out-stem> " +
                    "[bitrate] [frames] [rc=qp:26] [threads=N] [dthreads=N] [template=spatial.MOV] [dump] [mem]");
                return 1;
            }

            SharpMediaFoundationInterop.Log.SinkError = (m, ex) => Console.WriteLine($"  [mf error] {m}");
            var options = new Sbs2MvOptions
            {
                RateControl = Named(args, "rc"),
                TemplatePath = Named(args, "template"),
                DumpViews = args.Contains("dump"),
                ReportMemory = args.Contains("mem"),
            };
            if (args.Length > 3)
                options.Bitrate = uint.Parse(args[3]);
            if (args.Length > 4)
                options.Frames = int.Parse(args[4]);
            if (Named(args, "threads") is string threads)
                options.EncoderThreads = uint.Parse(threads);
            if (Named(args, "dthreads") is string decoderThreads)
                options.DecoderThreads = uint.Parse(decoderThreads);
            return Print(SpatialVideoCommands.Sbs2Mv(args[1], args[2], options));
        }
    }
}
