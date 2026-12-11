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

using Microsoft.Win32;
using SharpMediaFoundationInterop.WPF;
using SharpSpatialVideo;
using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace SharpSpatialVideoGUI
{
    /// <summary>
    /// Plays a spatial video, both eyes side by side - each decoded on its own, through Direct3D - and runs the converter's
    /// commands from the File menu, as the command line does: split, mvmux, sbs and sbs2mv.
    /// </summary>
    public partial class MainWindow : Window
    {
        private const string SpatialFilter = "Spatial video|*.mov;*.mp4|All files|*.*";
        private const string Mp4Filter = "MP4|*.mp4|All files|*.*";

        private SpatialPlayback _video;
        private GpuMediaControl _player;
        private bool _busy;

        public MainWindow()
        {
            InitializeComponent();

            // what the converter and Media Foundation write to the console, in the log: the debugger's output
            Console.SetOut(new LogWriter(this));
            SharpMediaFoundationInterop.Log.SinkError = (message, ex) => Console.WriteLine($"  [mf error] {message}");

            // a spatial video given on the command line, played
            var args = Environment.GetCommandLineArgs();
            if (args.Length > 1)
                Loaded += (s, e) => _ = OpenAsync(args[1]);
            Closed += (s, e) => ClosePlayer();
        }

        #region Playing

        private void Open_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Filter = SpatialFilter, Title = "Open a spatial video" };
            if (dialog.ShowDialog(this) == true)
                _ = OpenAsync(dialog.FileName);
        }

        /// <summary>
        /// Plans the spatial video, which reads it through once, off the UI thread; then plays its two eyes side by side,
        /// in a player of its own.
        /// </summary>
        private async Task OpenAsync(string path)
        {
            SetStatus($"Opening {Path.GetFileName(path)}...", busy: true);
            try
            {
                var video = await Task.Run(() => SpatialPlayback.Open(path));
                ClosePlayer();
                _video = video;
                _player = new GpuMediaControl { Source = video.CreateSource() };
                PlayerHost.Content = _player;
                Title = $"Spatial Video - {Path.GetFileName(path)}";
                string said = video.Video.EyeOrderSource switch
                {
                    EyeOrderSource.Sei => "as its SEI says",
                    EyeOrderSource.StereoViewBox => "as its stri box says",
                    _ => "nothing in it says which - as an iPhone's",
                };
                SetStatus($"{Path.GetFileName(path)}: {video.Video.Format.DisplayWidth}x{video.Video.Format.DisplayHeight} an eye, " +
                    $"{video.Video.FrameCount} frames, left and right side by side; the {(video.Video.BaseLayerIsLeftEye ? "left" : "right")} eye in the base layer, {said}", busy: false);
                WriteLog($"{Path.GetFileName(path)}: eyes: {video.Video.EyeOrderDetail}");
            }
            catch (Exception ex)
            {
                SetStatus($"{Path.GetFileName(path)} could not be opened: {ex.Message}", busy: false);
                WriteLog(ex.ToString());
            }
        }

        /// <summary>
        /// Stops the player, and lets go of the video once its threads have let go of it: they end on their own, a pass after
        /// being asked to.
        /// </summary>
        private void ClosePlayer()
        {
            var player = _player;
            var video = _video;
            _player = null;
            _video = null;
            PlayerHost.Content = null;
            player?.Dispose();
            if (video != null)
                Task.Delay(1000).ContinueWith(_ => video.Dispose());
        }

        #endregion

        #region Commands

        private void Split_Click(object sender, RoutedEventArgs e)
        {
            var input = new OpenFileDialog { Filter = SpatialFilter, Title = "Split: the spatial video" };
            if (input.ShowDialog(this) != true)
                return;
            var folder = new OpenFolderDialog
            {
                Title = "Split: the folder to write the two eyes to",
                InitialDirectory = SpatialVideoCommands.DefaultSplitFolder(input.FileName),
            };
            if (folder.ShowDialog(this) != true)
                return;
            Run("split", () => SpatialVideoCommands.Split(input.FileName, folder.FolderName));
        }

        private void Mux_Click(object sender, RoutedEventArgs e)
        {
            var left = new OpenFileDialog { Filter = Mp4Filter, Title = "Mux: the left eye's MP4" };
            if (left.ShowDialog(this) != true)
                return;
            var right = new OpenFileDialog { Filter = Mp4Filter, Title = "Mux: the right eye's MP4", InitialDirectory = Path.GetDirectoryName(left.FileName) };
            if (right.ShowDialog(this) != true)
                return;
            var output = new SaveFileDialog
            {
                Filter = "Spatial video|*.mov",
                Title = "Mux: the spatial video to write",
                InitialDirectory = Path.GetDirectoryName(left.FileName),
                FileName = Path.GetFileNameWithoutExtension(left.FileName) + "_spatial.mov",
            };
            if (output.ShowDialog(this) != true)
                return;

            // what the stereo pair is described with, of a pair not from split: built in, or of another spatial video
            string template = null;
            if (MessageBox.Show(this, "Take how the stereo pair is described from another spatial video (a template)?\n\n" +
                    "No uses the built in description; a pair split by this tool is put back exactly either way.",
                    "Mux", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            {
                var templateDialog = new OpenFileDialog { Filter = SpatialFilter, Title = "Mux: the template spatial video" };
                if (templateDialog.ShowDialog(this) != true)
                    return;
                template = templateDialog.FileName;
            }

            Run("mvmux", () => SpatialVideoCommands.MvMux(left.FileName, right.FileName, output.FileName, template), playAfter: output.FileName);
        }

        private void Sbs_Click(object sender, RoutedEventArgs e)
        {
            var input = new OpenFileDialog { Filter = SpatialFilter, Title = "Side by side: the spatial video" };
            if (input.ShowDialog(this) != true)
                return;
            string defaultPath = SpatialVideoCommands.DefaultSbsPath(input.FileName);
            var output = new SaveFileDialog
            {
                Filter = Mp4Filter,
                Title = "Side by side: the MP4 to write",
                InitialDirectory = Path.GetDirectoryName(defaultPath),
                FileName = Path.GetFileName(defaultPath),
            };
            if (output.ShowDialog(this) != true)
                return;

            var options = new SbsOptions();
            var dialog = new OptionsDialog("Side by side", options.Bitrate, "qp:22") { Owner = this };
            if (dialog.ShowDialog() != true)
                return;
            options.Bitrate = dialog.Bitrate;
            options.Frames = dialog.Frames;
            options.RateControl = dialog.RateControl;

            Run("sbs", () => SpatialVideoCommands.Sbs(input.FileName, output.FileName, options));
        }

        private void Sbs2Mv_Click(object sender, RoutedEventArgs e)
        {
            var input = new OpenFileDialog { Filter = Mp4Filter, Title = "Side by side to spatial video: the side by side MP4" };
            if (input.ShowDialog(this) != true)
                return;
            var output = new SaveFileDialog
            {
                Filter = "Spatial video|*.mov",
                Title = "Side by side to spatial video: where to write it - its name is the stem of what is written",
                InitialDirectory = Path.GetDirectoryName(input.FileName),
                FileName = Path.GetFileNameWithoutExtension(input.FileName) + "_spatial",
            };
            if (output.ShowDialog(this) != true)
                return;
            string stem = Path.Combine(Path.GetDirectoryName(output.FileName), Path.GetFileNameWithoutExtension(output.FileName));

            var options = new Sbs2MvOptions();
            var dialog = new OptionsDialog("Side by side to spatial video", options.Bitrate, "qp:26", sbs2mv: true) { Owner = this };
            if (dialog.ShowDialog() != true)
                return;
            options.Bitrate = dialog.Bitrate;
            options.Frames = dialog.Frames;
            options.RateControl = dialog.RateControl;
            options.EncoderThreads = dialog.EncoderThreads;
            options.DecoderThreads = dialog.DecoderThreads;
            options.TemplatePath = dialog.TemplatePath;
            options.DumpViews = dialog.DumpViews;
            options.ReportMemory = dialog.ReportMemory;

            Run("sbs2mv", () => SpatialVideoCommands.Sbs2Mv(input.FileName, stem, options));
        }

        /// <summary>
        /// Runs a command off the UI thread, one at a time, its report in the log - and where it wrote a spatial video, plays
        /// it after.
        /// </summary>
        private async void Run(string name, Func<CommandResult> command, string playAfter = null)
        {
            if (_busy)
            {
                MessageBox.Show(this, "A conversion is running: one at a time.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            _busy = true;
            SetCommandsEnabled(false);
            WriteLog($"{name}:");
            SetStatus($"Running {name}...", busy: true);
            var started = DateTime.Now;
            try
            {
                var result = await Task.Run(command);
                foreach (var line in result.Lines)
                    WriteLog(line);
                string took = $"{(DateTime.Now - started).TotalSeconds:F0} s";
                SetStatus(result.ExitCode == 0 ? $"{name} done in {took}." : $"{name} wrote nothing ({took}).", busy: false);
                if (result.ExitCode == 0 && playAfter != null && File.Exists(playAfter))
                    await OpenAsync(playAfter);
            }
            catch (Exception ex)
            {
                WriteLog(ex is NotSupportedException ? $"  {ex.Message}" : ex.ToString());
                SetStatus($"{name} failed: {ex.Message}", busy: false);
            }
            finally
            {
                _busy = false;
                SetCommandsEnabled(true);
            }
        }

        private void SetCommandsEnabled(bool enabled)
        {
            SplitItem.IsEnabled = enabled;
            MuxItem.IsEnabled = enabled;
            SbsItem.IsEnabled = enabled;
            Sbs2MvItem.IsEnabled = enabled;
        }

        private void Exit_Click(object sender, RoutedEventArgs e) => Close();

        private void About_Click(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

        #endregion

        private void SetStatus(string text, bool busy)
        {
            Status.Text = text;
            Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// A line in the log, from any thread: the debugger's output, of a Debug build alone - the status bar says what a
        /// command did, and the command line prints what it reports.
        /// </summary>
        internal void WriteLog(string line)
        {
            System.Diagnostics.Debug.WriteLine(line);
        }

        /// <summary>The console, written into the log a line at a time.</summary>
        private sealed class LogWriter : TextWriter
        {
            private readonly MainWindow _window;
            private readonly System.Text.StringBuilder _line = new System.Text.StringBuilder();

            public LogWriter(MainWindow window) => _window = window;

            public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;

            public override void Write(char value)
            {
                lock (_line)
                {
                    if (value == '\n')
                    {
                        _window.WriteLog(_line.ToString().TrimEnd('\r'));
                        _line.Clear();
                    }
                    else
                    {
                        _line.Append(value);
                    }
                }
            }
        }
    }
}
