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
            VersionText.Text = $"Version {version?.Split('+')[0]}";
            RuntimeText.Text = $"{RuntimeInformation.FrameworkDescription}, {RuntimeInformation.OSDescription} ({RuntimeInformation.ProcessArchitecture})";

            Components.ItemsSource = new[]
            {
                new { Name = "SharpSpatialVideo", Purpose = "Splitting, muxing and converting spatial video" },
                new { Name = "SharpMediaFoundationInterop", Purpose = "Decoding, encoding and showing the video" },
                new { Name = "SharpMP4", Purpose = "Reading and writing MP4 and the H.265 stream" },
            };
        }

        private void Ok_Click(object sender, RoutedEventArgs e) => Close();
    }
}
