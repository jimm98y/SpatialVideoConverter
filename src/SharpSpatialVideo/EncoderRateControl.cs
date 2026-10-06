using SharpMediaFoundationInterop.Transforms;

namespace SharpSpatialVideo
{
    /// <summary>
    /// How an encoder controls its rate, as written on the command line: "cbr" (the bitrate it was
    /// constructed with), "quality:N" (the encoder's quality mode, 0 to 100) or "qp:N" (a constant
    /// quantiser, the same for every picture type).
    ///
    /// Constant bitrate is Windows' HEVC encoder's default, and it spends far more on each
    /// key frame than on the pictures between them. Fine texture comes back sharp at every key frame
    /// and softens over the second after, on a steady beat - measured at 1.5 dB up at each key
    /// frame and falling from there. A constant quantiser, the same for I and P pictures, codes
    /// them all alike and the beat goes: flat through the key frames, at the same file size.
    /// </summary>
    public static class EncoderRateControl
    {
        public static void Apply(VideoEncoderOptions options, string rateControl)
        {
            var parts = rateControl.Split(':');
            switch (parts[0])
            {
                case "cbr":
                    options.RateControl = RateControlMode.ConstantBitrate;
                    break;

                case "quality":
                    options.RateControl = RateControlMode.Quality;
                    options.Quality = uint.Parse(parts[1]);
                    break;

                case "qp":
                    options.RateControl = RateControlMode.ConstantQp;
                    options.Qp = uint.Parse(parts[1]);
                    break;

                default:
                    throw new System.ArgumentException($"unknown rate control '{rateControl}'; use cbr, quality:N or qp:N");
            }
        }

        /// <summary>Warns about any property the encoder did not take, so a setting cannot fail silently.</summary>
        public static void ReportRejected(IMediaVideoEncoder encoder)
        {
            foreach (var setting in encoder.UnappliedSettings)
                System.Console.WriteLine($"  [encoder] {setting}");
        }
    }
}
