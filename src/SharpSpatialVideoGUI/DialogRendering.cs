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
