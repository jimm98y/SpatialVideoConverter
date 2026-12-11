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
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace SharpSpatialVideoGUI
{
    /// <summary>
    /// The options of a conversion that re-encodes, as the command line takes them: the bitrate, how many frames, the rate
    /// control - and of sbs2mv, the threads, a template, and what else it can write or report.
    /// </summary>
    public sealed class OptionsDialog : Window
    {
        private readonly TextBox _bitrate = new TextBox();
        private readonly TextBox _frames = new TextBox();
        private readonly TextBox _rateControl = new TextBox();
        private readonly TextBox _encoderThreads = new TextBox { Text = "0" };
        private readonly TextBox _decoderThreads = new TextBox { Text = "0" };
        private readonly TextBox _template = new TextBox();
        private readonly CheckBox _dump = new CheckBox { Content = "Write each view's coded stream beside the result (dump)" };
        private readonly CheckBox _memory = new CheckBox { Content = "Report the memory taken (mem)" };

        public uint Bitrate { get; private set; }
        public int Frames { get; private set; } = int.MaxValue;
        public string RateControl { get; private set; }
        public uint EncoderThreads { get; private set; }
        public uint DecoderThreads { get; private set; }
        public string TemplatePath { get; private set; }
        public bool DumpViews { get; private set; }
        public bool ReportMemory { get; private set; }

        public OptionsDialog(string title, uint bitrate, string rateControl, bool sbs2mv = false)
        {
            Title = title;
            Icon = BitmapFrame.Create(new Uri("pack://application:,,,/SpatialVideo.ico"));
            DialogRendering.UseSoftware(this);
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            _bitrate.Text = (bitrate / 1_000_000.0).ToString(CultureInfo.InvariantCulture);
            _rateControl.Text = rateControl;

            var grid = new Grid { Margin = new Thickness(16) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
            int row = 0;
            void Add(string label, FrameworkElement field, string hint = null)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var text = new TextBlock { Text = label, Margin = new Thickness(0, 4, 12, 4), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetRow(text, row);
                field.Margin = new Thickness(0, 4, 0, 4);
                if (hint != null)
                    field.ToolTip = hint;
                Grid.SetRow(field, row);
                Grid.SetColumn(field, 1);
                grid.Children.Add(text);
                grid.Children.Add(field);
                row++;
            }

            Add("Bitrate (Mbit/s)", _bitrate, "What the encoder aims for under cbr; under qp it is a ceiling the encoder is told of.");
            Add("Frames", _frames, "How many frames to convert: empty for all of them.");
            Add("Rate control", _rateControl, "cbr, quality:N (0 to 100) or qp:N (a constant quantiser).");
            if (sbs2mv)
            {
                Add("Encoder threads", _encoderThreads, "threads=N: 0 for the encoder's own choice.");
                Add("Decoder threads", _decoderThreads, "dthreads=N: 0 for the decoder's own choice.");
                var browse = new Button { Content = "...", Width = 32, Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0) };
                browse.Click += (s, e) =>
                {
                    var dialog = new OpenFileDialog { Filter = "Spatial video|*.mov;*.mp4|All files|*.*", Title = "A spatial video to describe the stereo pair as" };
                    if (dialog.ShowDialog(this) == true)
                        _template.Text = dialog.FileName;
                };
                var templatePanel = new DockPanel();
                DockPanel.SetDock(browse, Dock.Right);
                templatePanel.Children.Add(browse);
                templatePanel.Children.Add(_template);
                Add("Template", templatePanel, "template=: a spatial video to take how the stereo pair is described from; empty for the built in one.");
                Add("", _dump);
                Add("", _memory);
            }

            var ok = new Button { Content = "Convert", Width = 80, IsDefault = true, Margin = new Thickness(0, 0, 8, 0), Style = (Style)FindResource("AccentButtonStyle") };
            var cancel = new Button { Content = "Cancel", Width = 80, IsCancel = true };
            ok.Click += Ok_Click;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(buttons, row);
            Grid.SetColumnSpan(buttons, 2);
            grid.Children.Add(buttons);

            Content = grid;
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            if (!double.TryParse(_bitrate.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double megabits) || megabits <= 0 || megabits > 4000)
            {
                Refuse("The bitrate is a number of megabits a second, as 30.");
                return;
            }
            int frames = int.MaxValue;
            if (_frames.Text.Trim().Length > 0 && (!int.TryParse(_frames.Text, out frames) || frames <= 0))
            {
                Refuse("Frames is a number, or empty for all of them.");
                return;
            }
            string rateControl = _rateControl.Text.Trim();
            if (rateControl.Length > 0 && rateControl != "cbr" && !rateControl.StartsWith("qp:") && !rateControl.StartsWith("quality:"))
            {
                Refuse("The rate control is cbr, quality:N or qp:N.");
                return;
            }
            if (!uint.TryParse(_encoderThreads.Text, out uint encoderThreads) || !uint.TryParse(_decoderThreads.Text, out uint decoderThreads))
            {
                Refuse("Threads are a number, 0 for the codec's own choice.");
                return;
            }

            Bitrate = (uint)Math.Round(megabits * 1_000_000);
            Frames = frames;
            RateControl = rateControl.Length > 0 ? rateControl : null;
            EncoderThreads = encoderThreads;
            DecoderThreads = decoderThreads;
            TemplatePath = _template.Text.Trim().Length > 0 ? _template.Text.Trim() : null;
            DumpViews = _dump.IsChecked == true;
            ReportMemory = _memory.IsChecked == true;
            DialogResult = true;
        }

        private void Refuse(string message) => MessageBox.Show(this, message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
