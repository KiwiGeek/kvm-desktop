namespace JetKVM.Desktop.Native;

/// <summary>Which video codecs the native session offers to the JetKVM.</summary>
public static class VideoCodecChoice
{
    /// <summary>
    /// Offer H.265 when a Media Foundation HEVC decoder is present (the HEVC Video Extensions);
    /// otherwise offer H.264 only. The JetKVM picks H.265 from the offer when Auto/H.265 is set.
    /// </summary>
    public static bool OfferH265 => HevcCapability.IsDecoderAvailable;

    public static string DescribeOffer() =>
        OfferH265 ? "H.265 (HEVC decoder found), with H.264 fallback" : "H.264 (no HEVC decoder)";
}
