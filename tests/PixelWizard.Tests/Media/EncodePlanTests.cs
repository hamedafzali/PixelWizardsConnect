using PixelWizard.Core;
using PixelWizard.Core.Media;
using Xunit;

namespace PixelWizard.Tests.Media;

/// <summary>P7.1: what the H.264 pipeline re-opens its encoder with for each quality rung, and the frame scaling.</summary>
public class EncodePlanTests
{
    private static readonly IReadOnlyList<QualityRung> Rungs = QualityLadder.DefaultRungs;

    [Fact]
    public void NoRung_KeepsTheOriginalSizeRateAndBitrate()
    {
        var p = EncodePlan.For(1920, 1080, 15, null);
        Assert.Equal(new EncodePlan(1920, 1080, 15, 3_110_400), p);
    }

    [Fact]
    public void BestRung_EqualsNoRung()
    {
        Assert.Equal(EncodePlan.For(1920, 1080, 15, null), EncodePlan.For(1920, 1080, 15, Rungs[0]));
    }

    [Fact]
    public void LowerRungs_LowerBitrateRateAndSize_Monotonically()
    {
        var plans = Rungs.Where(r => !r.Jpeg).Select(r => EncodePlan.For(1920, 1080, 15, r)).ToArray();
        for (int i = 1; i < plans.Length; i++)
        {
            Assert.True(plans[i].Bitrate < plans[i - 1].Bitrate, $"bitrate rung {i}");
            Assert.True(plans[i].Fps <= plans[i - 1].Fps, $"fps rung {i}");
            Assert.True(plans[i].Width <= plans[i - 1].Width, $"width rung {i}");
        }
        Assert.Equal(new EncodePlan(960, 540, 8, 933_120), plans[^1]);
    }

    [Theory]
    [InlineData(1366, 768, 0.75)]
    [InlineData(1281, 721, 0.5)]
    [InlineData(100, 100, 0.1)]
    public void ScaledSize_IsEvenAndNeverLargerThanTheSource(int w, int h, double scale)
    {
        var (sw, sh) = EncodePlan.ScaledSize(w, h, scale);
        Assert.Equal(0, sw % 2);
        Assert.Equal(0, sh % 2);
        Assert.InRange(sw, 16, Math.Max(16, w));
        Assert.InRange(sh, 16, Math.Max(16, h));
    }

    [Fact]
    public void BitrateNeverDropsBelowTheFloor()
    {
        var tiny = new QualityRung(0, "t", 0.01, 5, 0.5);
        Assert.Equal(EncodePlan.MinBitrate, EncodePlan.For(640, 480, 15, tiny).Bitrate);
    }

    [Fact]
    public void FrameScaler_ReturnsTheSameFrameAtFullScale()
    {
        using var f = RawFrame.Rent(64, 48, "d");
        Assert.Same(f, FrameScaler.Scale(f, 1.0));
    }

    [Fact]
    public void FrameScaler_Halves_KeepsEvenSize_AndSamplesTheSource()
    {
        using var src = RawFrame.Rent(64, 48, "d");
        var px = src.Pixels;
        for (int y = 0; y < 48; y++)
            for (int x = 0; x < 64; x++)
            {
                int i = (y * 64 + x) * 4;
                px[i] = (byte)(x < 32 ? 10 : 200); px[i + 1] = (byte)(y < 24 ? 20 : 220); px[i + 2] = 0; px[i + 3] = 255;
            }
        using var half = FrameScaler.Scale(src, 0.5);
        Assert.Equal(32, half.Width);
        Assert.Equal(24, half.Height);
        var hp = half.Pixels;
        Assert.Equal(10, hp[(0 * 32 + 0) * 4]);
        Assert.Equal(200, hp[(0 * 32 + 31) * 4]);
        Assert.Equal(220, hp[(23 * 32 + 0) * 4 + 1]);
    }
}
