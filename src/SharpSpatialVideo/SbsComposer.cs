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

using System;

namespace SharpSpatialVideo
{
    /// <summary>Places the two eyes next to each other in a single NV12 frame.</summary>
    internal static class SbsComposer
    {
        /// <summary>
        /// Writes one decoded eye into its half of a <paramref name="width"/>*2 by
        /// <paramref name="height"/> NV12 frame. The decoded pictures are the coded size, so
        /// <paramref name="height"/> can be the display height to drop the conformance window
        /// padding at the bottom. Placing each eye as it arrives means neither has to be kept until
        /// the other comes.
        /// </summary>
        public static void PlaceEye(byte[] eye, int codedWidth, int codedHeight, int width, int height,
            byte[] output, bool rightHalf)
        {
            int outWidth = width * 2;
            int x = rightHalf ? width : 0;

            // Luma: each output row is the left row followed by the right row.
            for (int y = 0; y < height; y++)
                Buffer.BlockCopy(eye, y * codedWidth, output, y * outWidth + x, width);

            // Chroma is interleaved and half height, so it splits at the same byte offset.
            int srcChroma = codedWidth * codedHeight;
            int dstChroma = outWidth * height;
            for (int y = 0; y < height / 2; y++)
                Buffer.BlockCopy(eye, srcChroma + y * codedWidth, output, dstChroma + y * outWidth + x, width);
        }

        /// <summary>
        /// Takes the left half of a side by side frame, as an NV12 picture of the coded size the
        /// encoder wants. The source rows are the coded width; the half that is wanted is the
        /// first <paramref name="width"/> samples of each.
        /// </summary>
        public static byte[] CropLeft(byte[] frame, int codedWidth, int codedHeight,
            int width, int height, int outCodedWidth, int outCodedHeight, byte[] output = null) =>
            Crop(frame, 0, codedWidth, codedHeight, width, height, outCodedWidth, outCodedHeight, output);

        /// <summary>The right half of a side by side frame.</summary>
        public static byte[] CropRight(byte[] frame, int codedWidth, int codedHeight,
            int width, int height, int outCodedWidth, int outCodedHeight, byte[] output = null) =>
            Crop(frame, width, codedWidth, codedHeight, width, height, outCodedWidth, outCodedHeight, output);

        /// <remarks>
        /// Pass <paramref name="output"/> to crop into an existing buffer instead of a new one. A
        /// crop is 3 MB, and a conversion makes two per frame; reusing them keeps that off the
        /// large object heap, which is only collected on a full collection.
        /// </remarks>
        private static byte[] Crop(byte[] frame, int x, int codedWidth, int codedHeight,
            int width, int height, int outCodedWidth, int outCodedHeight, byte[] output)
        {
            output ??= new byte[outCodedWidth * outCodedHeight * 3 / 2];

            for (int y = 0; y < height; y++)
                Buffer.BlockCopy(frame, y * codedWidth + x, output, y * outCodedWidth, width);

            // The rows past the picture repeat the last one, so the padding the encoder codes is
            // cheap rather than an edge it has to spend bits on.
            for (int y = height; y < outCodedHeight; y++)
                Buffer.BlockCopy(output, (height - 1) * outCodedWidth, output, y * outCodedWidth, width);

            int sourceChroma = codedWidth * codedHeight;
            int outputChroma = outCodedWidth * outCodedHeight;
            for (int y = 0; y < height / 2; y++)
                Buffer.BlockCopy(frame, sourceChroma + y * codedWidth + x,
                    output, outputChroma + y * outCodedWidth, width);

            for (int y = height / 2; y < outCodedHeight / 2; y++)
                Buffer.BlockCopy(output, outputChroma + (height / 2 - 1) * outCodedWidth,
                    output, outputChroma + y * outCodedWidth, width);

            return output;
        }
    }
}
