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
using System.Collections.Generic;
using System.Linq;

namespace SharpSpatialVideo
{
    /// <summary>Where a spatial video's eye order was found out.</summary>
    internal enum EyeOrderSource
    {
        /// <summary>
        /// The three dimensional reference displays information SEI of the sample entry, through the video parameter
        /// set's view ids - as Apple's HEVC Stereo Video Interoperability Profile, Annex A, says it is established.
        /// </summary>
        Sei,

        /// <summary>The stereo-view information box ('stri').</summary>
        StereoViewBox,

        /// <summary>Neither said: the base layer taken as the right eye, as measured on Apple's recordings.</summary>
        Default
    }

    /// <summary>
    /// Which eye a spatial video's base layer is, and how that was found out: from the SEI the stereo profile puts in the
    /// sample entry, then from the 'stri' box, and only where neither says, as Apple's recordings have it.
    /// </summary>
    /// <remarks>
    /// <para>The stereo profile lets either eye be the base layer. The SEI's left_view_id and right_view_id name each eye's
    /// view id, and the video parameter set's extension gives each layer's: its layer_id_in_nuh, the view order index
    /// of its dimension_id, and the view_id_val of that. An iPhone recording has left_view_id 1 and right_view_id 0 over
    /// view ids 0 and 1, so its base layer is the right eye - not the base-is-left layout the profile recommends.</para>
    /// <para>The 'stri' box says which eyes are present and whether their order is reversed. Apple's spatial media
    /// specification (1.4.3) leaves multiview coding with no implied order, the flag at 0, and says the box's eye flags
    /// do not signal how the eyes are stored: of an MV-HEVC track, the box does not say which layer is which eye, and
    /// it decides only where it says there is one eye alone.</para>
    /// </remarks>
    internal sealed class EyeOrder
    {
        /// <summary>
        /// Which eye the base layer is where nothing in the file says: the right, measured from the disparity between the
        /// decoded views of Apple's recordings - a feature sits further right in the left eye, and there it sits further
        /// right in the dependent view.
        /// </summary>
        public const bool DefaultBaseLayerIsLeftEye = false;

        public bool BaseLayerIsLeftEye { get; }
        public EyeOrderSource Source { get; }

        /// <summary>What each place said, for a report.</summary>
        public string Detail { get; }

        public string BaseEye => BaseLayerIsLeftEye ? "left" : "right";
        public string DependentEye => BaseLayerIsLeftEye ? "right" : "left";

        private EyeOrder(bool baseLayerIsLeftEye, EyeOrderSource source, string detail)
        {
            BaseLayerIsLeftEye = baseLayerIsLeftEye;
            Source = source;
            Detail = detail;
        }

        /// <summary>The eye order of a spatial video: of its sample entry's parameter sets and SEI, then of its 'stri' box.</summary>
        public static EyeOrder Of(MvHevcTrack track) =>
            Of(track.BaseParameterSets.Concat(track.LayerParameterSets), track.StereoViewInfo);

        /// <summary>
        /// The eye order parameter sets say - a video parameter set and the SEI, as a template's are - and then a 'stri'
        /// box's flags, where there is one.
        /// </summary>
        public static EyeOrder Of(IEnumerable<byte[]> parameterSets, byte? stereoViewInfo = null)
        {
            var said = new List<string>();

            bool? fromSei = FromSei(parameterSets, said);
            if (fromSei != null)
                return new EyeOrder(fromSei.Value, EyeOrderSource.Sei, Join(said, stereoViewInfo));

            bool? fromBox = FromStereoViewBox(stereoViewInfo, said);
            if (fromBox != null)
                return new EyeOrder(fromBox.Value, EyeOrderSource.StereoViewBox, string.Join("; ", said));

            said.Add($"the base layer taken as the {(DefaultBaseLayerIsLeftEye ? "left" : "right")} eye, as Apple's recordings have it");
            return new EyeOrder(DefaultBaseLayerIsLeftEye, EyeOrderSource.Default, string.Join("; ", said));
        }

        private static string Join(List<string> said, byte? stereoViewInfo)
        {
            if (stereoViewInfo.HasValue)
                said.Add(DescribeBox(stereoViewInfo.Value));
            return string.Join("; ", said);
        }

        /// <summary>
        /// Which eye the base layer is, as the three dimensional reference displays information SEI names the eyes' view
        /// ids and the video parameter set gives the base layer's; null where they do not say.
        /// </summary>
        private static bool? FromSei(IEnumerable<byte[]> parameterSets, List<string> said)
        {
            var parser = new MvHevcParser();
            try
            {
                parser.ParseParameterSets(parameterSets);
            }
            catch (Exception ex)
            {
                said.Add($"the parameter sets did not parse: {ex.Message}");
                return null;
            }

            var displays = parser.Context.SeiPayload?.ThreeDimensionalReferenceDisplaysInfo;
            if (displays?.LeftViewId == null || displays.RightViewId == null || displays.LeftViewId.Length == 0 || displays.RightViewId.Length == 0)
            {
                said.Add("no 3D reference displays SEI");
                return null;
            }
            ulong left = displays.LeftViewId[0], right = displays.RightViewId[0];

            ulong? baseView = BaseViewId(parser, said);
            if (baseView == null)
                return null;

            string sei = $"SEI left_view_id {left}, right_view_id {right}, base layer view id {baseView}";
            if (left == right || (baseView != left && baseView != right))
            {
                said.Add($"{sei}: names neither eye the base layer's");
                return null;
            }
            bool baseIsLeft = baseView == left;
            said.Add($"{sei}: the base layer is the {(baseIsLeft ? "left" : "right")} eye");
            return baseIsLeft;
        }

        /// <summary>
        /// The base layer's view id, as Annex A of the stereo profile establishes it: its index in layer_id_in_nuh[], the
        /// view order index its dimension_id[][] gives in the multiview dimension, and view_id_val[] of that.
        /// </summary>
        private static ulong? BaseViewId(MvHevcParser parser, List<string> said)
        {
            var extension = parser.Context.VideoParameterSetRbsp?.VpsExtension;
            if (extension == null)
            {
                said.Add("no video parameter set extension");
                return null;
            }

            var mask = extension.ScalabilityMaskFlag;
            if (mask == null || mask.Length < 2 || mask[1] == 0)
            {
                said.Add("the video parameter set declares no multiview dimension");
                return null;
            }

            // the base layer is the layer of nuh_layer_id 0, the first of layer_id_in_nuh[]
            int layer = Array.IndexOf(extension.LayerIdInNuh ?? new uint[] { 0 }, 0u);
            if (layer < 0)
                layer = 0;

            // dimension_id[][] lists a value for each scalability dimension present, in order: the multiview one comes
            // after the depth one, where that is present too
            int dimension = mask[0] != 0 ? 1 : 0;
            var ids = extension.DimensionId;
            ulong viewOrderIndex = ids != null && layer < ids.Length && ids[layer] != null && dimension < ids[layer].Length
                ? ids[layer][dimension]
                : (ulong)layer;

            var values = extension.ViewIdVal;
            return values != null && viewOrderIndex < (ulong)values.Length ? values[viewOrderIndex] : viewOrderIndex;
        }

        /// <summary>
        /// Which eye the base layer is, as the 'stri' box says: only where it says there is one eye alone. Of both eyes it
        /// does not say how they are stored, and of multiview coding there is no implied order (Apple's spatial media
        /// specification, 1.4.3).
        /// </summary>
        private static bool? FromStereoViewBox(byte? stereoViewInfo, List<string> said)
        {
            if (!stereoViewInfo.HasValue)
            {
                said.Add("no stri box");
                return null;
            }

            byte value = stereoViewInfo.Value;
            said.Add(DescribeBox(value));
            bool left = (value & 0x01) != 0, right = (value & 0x02) != 0;
            if (left != right)
                return left;
            return null;
        }

        private static string DescribeBox(byte value) =>
            $"stri 0x{value:X2} (has_left {value & 1}, has_right {(value >> 1) & 1}, reversed {(value >> 3) & 1}): " +
            ((value & 0x03) == 0x03
                ? "both eyes present - of multiview coding it says nothing of which layer holds which"
                : "one eye present");
    }
}
