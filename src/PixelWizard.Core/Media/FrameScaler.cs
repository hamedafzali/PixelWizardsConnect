using System.Runtime.InteropServices;

namespace PixelWizard.Core.Media;

/// <summary>Resolution scaling of a captured frame before encoding (a lower quality rung sends fewer pixels).</summary>
public static class FrameScaler
{
    /// <summary>
    /// Returns <paramref name="source"/> itself when no scaling is needed, otherwise a new, smaller frame
    /// (nearest neighbour, even dimensions); the caller still disposes the source.
    /// </summary>
    public static RawFrame Scale(RawFrame source, double scale)
    {
        var (w, h) = EncodePlan.ScaledSize(source.Width, source.Height, scale);
        if (w == source.Width && h == source.Height) return source;
        var dst = RawFrame.Rent(w, h, source.DisplayId);
        var src = MemoryMarshal.Cast<byte, uint>(source.Pixels);
        var outp = MemoryMarshal.Cast<byte, uint>(dst.Pixels);
        int srcStride = source.Stride / 4, dstStride = dst.Stride / 4;
        for (int y = 0; y < h; y++)
        {
            int sy = (int)((long)y * source.Height / h);
            var srow = src.Slice(sy * srcStride, source.Width);
            var drow = outp.Slice(y * dstStride, w);
            for (int x = 0; x < w; x++) drow[x] = srow[(int)((long)x * source.Width / w)];
        }
        return dst;
    }
}
