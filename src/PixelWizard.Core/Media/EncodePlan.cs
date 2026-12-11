namespace PixelWizard.Core.Media;

/// <summary>
/// What the H.264 encoder should be opened with for a given captured frame size and quality rung. Pure, so the
/// size, rate and bitrate arithmetic is tested without FFmpeg. Dimensions are always even (H.264 yuv420p).
/// </summary>
public readonly record struct EncodePlan(int Width, int Height, int Fps, int Bitrate)
{
    public const int MinBitrate = 150_000;

    /// <summary>
    /// About 0.1 bit per pixel per frame of the full-size picture at the base rate, within 1..8 Mbps, is the base
    /// bitrate; the rung scales it by its factor (never below <see cref="MinBitrate"/>). Resolution is the
    /// source size times the rung's scale, rounded down to even and at least 16.
    /// </summary>
    public static EncodePlan For(int sourceWidth, int sourceHeight, int baseFps, QualityRung? rung)
    {
        long baseBitrate = Math.Clamp((long)sourceWidth * sourceHeight * baseFps / 10, 1_000_000, 8_000_000);
        if (rung == null || rung.Jpeg) return new EncodePlan(sourceWidth, sourceHeight, baseFps, (int)baseBitrate);
        var (w, h) = ScaledSize(sourceWidth, sourceHeight, rung.Scale);
        int bitrate = (int)Math.Max(MinBitrate, baseBitrate * rung.BitrateFactor);
        return new EncodePlan(w, h, Math.Max(1, rung.Fps), bitrate);
    }

    public static (int Width, int Height) ScaledSize(int width, int height, double scale)
    {
        if (scale >= 1) return (width, height);
        int w = Math.Max(16, RawFrame.EvenFloor((int)(width * scale)));
        int h = Math.Max(16, RawFrame.EvenFloor((int)(height * scale)));
        return (Math.Min(w, width), Math.Min(h, height));
    }
}
