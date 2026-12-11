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

namespace SharpSpatialVideo.Tests;

/// <summary>
/// Which eye the base layer is, as <see cref="EyeOrder"/> finds it out: from the SEI through the video parameter set's
/// view ids, then from the 'stri' box, and only then as Apple's recordings have it.
/// </summary>
[TestClass]
public class EyeOrderTests
{
    /// <summary>
    /// Apple's eye mapping SEI with its two view ids swapped: left_view_id 0, right_view_id 1 - the base layer the left
    /// eye, the layout the stereo profile recommends. In the payload left_view_id 1 and right_view_id 0 are the bits
    /// 010 and 1, at bits 13 to 16; swapped, 1 and 010, the payload's second and third bytes 0x0A 0x80 become 0x0D 0x00.
    /// </summary>
    public const string LeftFirstSeiHex = "4E01B004040D002080";

    private static byte[] FromHex(string hex) => Convert.FromHexString(hex);

    private static byte[] TemplateVps => MultiviewTemplate.ParameterSets()[0];

    [TestMethod]
    public void ApplesTemplateSaysTheBaseLayerIsTheRightEye()
    {
        var eyes = EyeOrder.Of(MultiviewTemplate.ParameterSets());

        Assert.AreEqual(EyeOrderSource.Sei, eyes.Source, eyes.Detail);
        Assert.IsFalse(eyes.BaseLayerIsLeftEye, eyes.Detail);
    }

    [TestMethod]
    public void TheSeiDecidesWhicheverEyeItPutsFirst()
    {
        var eyes = EyeOrder.Of(new[] { TemplateVps, FromHex(LeftFirstSeiHex) });

        Assert.AreEqual(EyeOrderSource.Sei, eyes.Source, eyes.Detail);
        Assert.IsTrue(eyes.BaseLayerIsLeftEye, eyes.Detail);
    }

    /// <summary>The SEI is preferred to the box, which says nothing of layers where both eyes are present.</summary>
    [TestMethod]
    public void TheSeiComesBeforeTheBox()
    {
        var eyes = EyeOrder.Of(new[] { TemplateVps, FromHex(LeftFirstSeiHex) }, stereoViewInfo: 0x02);

        Assert.AreEqual(EyeOrderSource.Sei, eyes.Source, eyes.Detail);
        Assert.IsTrue(eyes.BaseLayerIsLeftEye, eyes.Detail);
    }

    /// <summary>Without the SEI, a box saying there is one eye alone says which: a track of one eye.</summary>
    [TestMethod]
    public void WithoutTheSeiABoxOfOneEyeDecides()
    {
        var left = EyeOrder.Of(new[] { TemplateVps }, stereoViewInfo: 0x01);
        var right = EyeOrder.Of(new[] { TemplateVps }, stereoViewInfo: 0x02);

        Assert.AreEqual(EyeOrderSource.StereoViewBox, left.Source, left.Detail);
        Assert.IsTrue(left.BaseLayerIsLeftEye, left.Detail);
        Assert.AreEqual(EyeOrderSource.StereoViewBox, right.Source, right.Detail);
        Assert.IsFalse(right.BaseLayerIsLeftEye, right.Detail);
    }

    /// <summary>
    /// A box of both eyes does not say which layer holds which - Apple's spatial media specification gives multiview
    /// coding no implied order - so without the SEI the default decides, even of a box marked reversed.
    /// </summary>
    [TestMethod]
    public void WithoutTheSeiABoxOfBothEyesLeavesItToTheDefault()
    {
        foreach (byte box in new byte[] { 0x03, 0x0B })
        {
            var eyes = EyeOrder.Of(new[] { TemplateVps }, stereoViewInfo: box);

            Assert.AreEqual(EyeOrderSource.Default, eyes.Source, eyes.Detail);
            Assert.AreEqual(EyeOrder.DefaultBaseLayerIsLeftEye, eyes.BaseLayerIsLeftEye, eyes.Detail);
        }
    }

    [TestMethod]
    public void WithNothingTheDefaultDecides()
    {
        var eyes = EyeOrder.Of(Array.Empty<byte[]>());

        Assert.AreEqual(EyeOrderSource.Default, eyes.Source, eyes.Detail);
        Assert.AreEqual(EyeOrder.DefaultBaseLayerIsLeftEye, eyes.BaseLayerIsLeftEye, eyes.Detail);
    }
}
