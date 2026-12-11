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

using SharpSpatialVideoGUI.Properties;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;

namespace SharpSpatialVideoGUI
{
    /// <summary>The application's name and version, what it is built with, and what it runs on.</summary>
    public partial class AboutWindow : Window
    {
        public AboutWindow()
        {
            InitializeComponent();
            DialogRendering.UseSoftware(this);

            var assembly = typeof(App).Assembly;
            string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? assembly.GetName().Version?.ToString();
            // the source revision the SDK appends after a '+' is more than a reader needs
            VersionText.Text = string.Format(Strings.AboutVersion, version?.Split('+')[0]);
            RuntimeText.Text = $"{RuntimeInformation.FrameworkDescription}, {RuntimeInformation.OSDescription} ({RuntimeInformation.ProcessArchitecture})";

            Components.ItemsSource = new[]
            {
                new { Name = "SharpSpatialVideo", Purpose = Strings.AboutSharpSpatialVideo },
                new { Name = "SharpMediaFoundationInterop", Purpose = Strings.AboutSharpMediaFoundationInterop },
                new { Name = "SharpMP4", Purpose = Strings.AboutSharpMP4 },
            };
        }

        private void Ok_Click(object sender, RoutedEventArgs e) => Close();
    }
}
