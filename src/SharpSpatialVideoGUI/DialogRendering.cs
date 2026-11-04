using System.Windows;
using System.Windows.Interop;

namespace SharpSpatialVideoGUI
{
    internal static class DialogRendering
    {
        /// <summary>
        /// Renders a dialog in software. On the GPU, as WPF renders by default, a dialog sometimes opens all white: laid
        /// out and responding, but with its first frame never put on the screen - seen on ARM64, with the Fluent theme,
        /// about one opening in three. A dialog of text and buttons loses nothing in software, and always shows. The main
        /// window, which plays video, stays on the GPU.
        /// </summary>
        public static void UseSoftware(Window dialog)
        {
            dialog.SourceInitialized += (s, e) =>
            {
                if (PresentationSource.FromVisual(dialog) is HwndSource source)
                    source.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
            };
        }
    }
}
