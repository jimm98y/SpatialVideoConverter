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

using System.Diagnostics;
using System.Text;

namespace SharpSpatialVideo.Tests;

/// <summary>
/// Runs ffmpeg, which is the only independent answer on Windows to what a spatial video's two
/// views should contain: nothing else here decodes both of them. What the conversions produce is
/// checked against it rather than against themselves.
/// </summary>
internal static class Ffmpeg
{
    /// <summary>
    /// An ffmpeg to use, of MV-HEVC support - what the tests check the views against: the
    /// SHARPSPATIAL_FFMPEG environment variable first, then PATH, then a build downloaded into the
    /// Downloads folder - in it, or a folder or two down, as an unpacked release lies - the newest
    /// first. One without MV-HEVC support, as a system's own older ffmpeg may be, is passed over for
    /// the next. Null when there is none, which skips the tests that need it rather than failing them.
    /// </summary>
    public static string Locate() => _located.Value;

    private static readonly Lazy<string> _located = new Lazy<string>(() =>
    {
        foreach (var candidate in Candidates())
        {
            try
            {
                if (File.Exists(candidate) && DecodesMultiview(candidate))
                    return candidate;
            }
            catch (ArgumentException)
            {
                // a malformed PATH entry is not worth failing over
            }
        }
        return null;
    });

    private static IEnumerable<string> Candidates()
    {
        string executable = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";

        string configured = Environment.GetEnvironmentVariable("SHARPSPATIAL_FFMPEG");
        if (!string.IsNullOrEmpty(configured))
            yield return Directory.Exists(configured) ? Path.Combine(configured, executable) : configured;

        string path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var directory in path.Split(Path.PathSeparator))
            if (!string.IsNullOrWhiteSpace(directory))
                yield return Path.Combine(directory.Trim(), executable);

        string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (!Directory.Exists(downloads))
            yield break;
        yield return Path.Combine(downloads, executable);
        var found = new List<FileInfo>();
        foreach (var folder in SafeDirectories(downloads))
        {
            found.Add(new FileInfo(Path.Combine(folder, executable)));
            found.Add(new FileInfo(Path.Combine(folder, "bin", executable)));
            foreach (var inner in SafeDirectories(folder))
                found.Add(new FileInfo(Path.Combine(inner, "bin", executable)));
        }
        foreach (var file in found.Where(f => f.Exists).OrderByDescending(f => f.LastWriteTimeUtc))
            yield return file.FullName;
    }

    private static IEnumerable<string> SafeDirectories(string directory)
    {
        try
        {
            return Directory.GetDirectories(directory);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>
    /// Whether an ffmpeg decodes MV-HEVC: its HEVC decoder takes -view_ids, as of ffmpeg 7.1.
    /// </summary>
    private static bool DecodesMultiview(string ffmpeg)
    {
        try
        {
            var info = new ProcessStartInfo(ffmpeg, "-hide_banner -h decoder=hevc")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var process = Process.Start(info);
            var error = process.StandardError.ReadToEndAsync();
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(10_000);
            return output.Contains("view_ids") || error.Result.Contains("view_ids");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// A hash of each decoded picture. The view is chosen with -view_ids, which is what an ffmpeg
    /// without MV-HEVC support rejects; for an ordinary file it is left out. yuv420p matters:
    /// -pix_fmt gray silently converts limited range to full, and every frame then differs by a
    /// few levels for no reason.
    /// </summary>
    public static List<string> FrameHashes(string input, int? viewId = null, int? frames = null)
    {
        string view = viewId.HasValue ? $"-view_ids {viewId} " : "";
        string limit = frames.HasValue ? $"-frames:v {frames} " : "";
        string output = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.framemd5");

        try
        {
            Run($"-y -v error {view}-i \"{input}\" {limit}-map 0:v:0 -pix_fmt yuv420p -f framemd5 \"{output}\"");

            return File.ReadAllLines(output)
                .Where(line => !line.StartsWith("#") && line.Length > 0)
                .Select(line => line.Split(',').Last().Trim())
                .ToList();
        }
        finally
        {
            if (File.Exists(output))
                File.Delete(output);
        }
    }

    /// <summary>
    /// When each picture is shown, in seconds, as ffmpeg times it - its edit list applied, and of a
    /// stream whose pictures are marked not to be output, those that are. Of one view where given.
    /// </summary>
    public static List<double> FrameTimes(string input, int? viewId = null)
    {
        string view = viewId.HasValue ? $"-view_ids {viewId} " : "";
        string output = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.framemd5");

        try
        {
            Run($"-y -v error {view}-i \"{input}\" -map 0:v:0 -fps_mode passthrough -enc_time_base demux -f framemd5 \"{output}\"");

            // of the container's own time base - left to itself, framemd5 rounds to the frame rate's,
            // and a recording's ticks are finer: "#tb 0: 1/600", then "stream, dts, pts, duration,
            // size, hash" a frame
            var lines = File.ReadAllLines(output);
            var timeBase = lines.First(line => line.StartsWith("#tb 0:")).Substring(6).Trim().Split('/');
            double tick = double.Parse(timeBase[0]) / double.Parse(timeBase[1]);
            return lines
                .Where(line => !line.StartsWith("#") && line.Length > 0)
                .Select(line => long.Parse(line.Split(',')[2].Trim()) * tick)
                .ToList();
        }
        finally
        {
            if (File.Exists(output))
                File.Delete(output);
        }
    }

    /// <summary>
    /// How close two sets of pictures are, in dB. The frames are paired by index rather than by
    /// timestamp - a recording's timing is its own business, and two files that hold the same
    /// pictures may still stamp them differently.
    /// </summary>
    public static double Psnr(string first, string second, string firstFilter = null,
        string secondFilter = null, int? viewId = null, int? frames = null)
    {
        string view = viewId.HasValue ? $"-view_ids {viewId} " : "";
        string trim = frames.HasValue ? $",trim=end_frame={frames}" : "";
        string a = $"[0:v:0]{Prefix(firstFilter)}setpts=N/TB{trim}[a];";
        string b = $"[1:v:0]{Prefix(secondFilter)}setpts=N/TB{trim}[b];";

        string output = Run($"-v info {view}-i \"{first}\" -i \"{second}\" " +
            $"-filter_complex \"{a}{b}[a][b]psnr\" -f null -");

        // The line ends with: PSNR y:.. u:.. v:.. average:37.01 min:.. max:..
        var match = System.Text.RegularExpressions.Regex.Match(output, @"average:([0-9.]+)");
        Assert.IsTrue(match.Success, $"ffmpeg reported no PSNR:\n{output}");
        return double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Encodes one view of a spatial video as an ordinary HEVC file - what an editor would hand
    /// back after working on one eye.
    /// </summary>
    /// <param name="slices">How many slices each picture is coded as.</param>
    public static void EncodeView(string input, int viewId, string output, int frames, int slices = 1)
    {
        Run($"-y -v error -view_ids {viewId} -i \"{input}\" -frames:v {frames} " +
            $"-c:v libx265 -preset ultrafast -x265-params log-level=none:keyint=30:min-keyint=30:slices={slices} " +
            $"-tag:v hvc1 \"{output}\"");
    }

    private static string Prefix(string filter) => string.IsNullOrEmpty(filter) ? "" : filter + ",";

    private static string Run(string arguments)
    {
        string ffmpeg = Locate();
        Assert.IsNotNull(ffmpeg, "no ffmpeg found");

        var info = new ProcessStartInfo(ffmpeg, arguments)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using var process = Process.Start(info);
        var captured = new StringBuilder();
        captured.Append(process.StandardError.ReadToEnd());
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        Assert.AreEqual(0, process.ExitCode,
            $"ffmpeg {arguments}\n{captured}");

        return captured.ToString();
    }
}
