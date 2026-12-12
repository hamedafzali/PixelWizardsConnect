using System.Text.RegularExpressions;
using PixelWizard.MacHost;
using Xunit;

namespace PixelWizard.Tests.Capture;

/// <summary>Fail-closed contract of the ScreenCaptureKit filter refresh: no frame unless a filter exists and every registered exclusion window resolved.</summary>
public class ScreenCaptureKitFailClosedTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(int.MaxValue)]
    public void NoFilter_NeverProducesAFrame(int unresolved) =>
        Assert.False(ExclusionResolver.MayProduceFrame(false, unresolved));

    [Fact]
    public void FilterWithNothingUnresolved_ProducesAFrame() =>
        Assert.True(ExclusionResolver.MayProduceFrame(true, 0));

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(int.MaxValue)]
    public void FilterWithUnresolvedWindows_ProducesNoFrame(int unresolved) =>
        Assert.False(ExclusionResolver.MayProduceFrame(true, unresolved));

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void NegativeCounts_AreNotAllowedThrough(int unresolved)
    {
        // Documented behaviour: only exactly 0 means "all resolved"; a nonsense count fails closed.
        Assert.False(ExclusionResolver.MayProduceFrame(true, unresolved));
        Assert.False(ExclusionResolver.CanProduceFrame(unresolved));
    }

    // Mirrors the EnsureFilter sequence: resolve the registry against what SCK lists, count unresolved, decide.
    private static bool Frame(IReadOnlyCollection<long> wanted, IEnumerable<uint> sckWindows, bool filterBuilt = true)
    {
        var (_, unresolved) = ExclusionResolver.Resolve(wanted, sckWindows);
        return ExclusionResolver.MayProduceFrame(filterBuilt, unresolved.Count);
    }

    [Fact]
    public void RebuildSucceedsButOverlayUnresolved_NoFrame_ThenRetryResolves_Frame()
    {
        var wanted = new long[] { 100, 200 };
        Assert.False(Frame(wanted, new uint[] { 100 }));          // overlay 200 not listed yet
        Assert.True(Frame(wanted, new uint[] { 100, 200, 300 })); // next retry sees it
    }

    [Fact]
    public void EmptyRegistry_ProducesFrame() =>
        Assert.True(Frame(Array.Empty<long>(), new uint[] { 1, 2 }));

    [Fact]
    public void RegistryGainsWindowSckDoesNotList_NoFrame()
    {
        var sck = new uint[] { 100 };
        Assert.True(Frame(new long[] { 100 }, sck));
        Assert.False(Frame(new long[] { 100, 999 }, sck));
    }

    [Fact]
    public void InvalidWindowNumbers_AreUnresolved_SoNoFrame()
    {
        Assert.False(Frame(new long[] { 0 }, new uint[] { 0 }));
        Assert.False(Frame(new long[] { -5 }, new uint[] { 1 }));
        Assert.False(Frame(new long[] { (long)uint.MaxValue + 1 }, new uint[] { 1 }));
    }

    [Fact]
    public void FailedRebuildWithoutFilter_NoFrame_EvenWithEmptyRegistry() =>
        Assert.False(Frame(Array.Empty<long>(), Array.Empty<uint>(), filterBuilt: false));

    [Fact]
    public void UnresolvedWindows_StillScheduleARetry_SoABlankStreamRecovers()
    {
        var retry = FilterRefreshPolicy.UnresolvedRetry;
        Assert.True(FilterRefreshPolicy.NeedsRefresh(true, 3, 3, TimeSpan.FromSeconds(1), 1, retry));
        Assert.True(FilterRefreshPolicy.NeedsRefresh(true, 3, 3, TimeSpan.FromSeconds(1), int.MaxValue, retry + TimeSpan.FromSeconds(10)));
        // not before the retry interval, and not at all once everything is resolved
        Assert.False(FilterRefreshPolicy.NeedsRefresh(true, 3, 3, TimeSpan.FromSeconds(1), 1, retry - TimeSpan.FromMilliseconds(1)));
        Assert.False(FilterRefreshPolicy.NeedsRefresh(true, 3, 3, TimeSpan.FromSeconds(1), 0, retry));
    }

    private static string EnsureFilterBody()
    {
        string? path = null;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "src", "PixelWizard.MacHost", "ScreenCaptureKitImageSource.cs");
            if (File.Exists(p)) { path = p; break; }
        }
        Assert.True(path != null, "ScreenCaptureKitImageSource.cs not found from the test output directory");
        var text = File.ReadAllText(path!);
        int start = text.IndexOf("private bool EnsureFilter()", StringComparison.Ordinal);
        Assert.True(start >= 0, "EnsureFilter not found");
        int open = text.IndexOf('{', start);
        int depth = 0, i = open;
        for (; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) break;
        }
        return text.Substring(open, i - open + 1);
    }

    [Fact]
    public void EnsureFilter_EveryReturnGoesThroughMayProduceFrame_AndNeverReturnsTrue()
    {
        var body = EnsureFilterBody();
        var returns = Regex.Matches(body, @"\breturn\b[^;]*;").Select(m => m.Value).ToList();
        Assert.NotEmpty(returns);
        foreach (var r in returns)
            Assert.Contains("ExclusionResolver.MayProduceFrame(", r);
        Assert.DoesNotContain("return true", body);
        Assert.DoesNotContain("return !", body);
    }
}
