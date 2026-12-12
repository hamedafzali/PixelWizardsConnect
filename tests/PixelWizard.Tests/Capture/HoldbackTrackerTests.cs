using System.Collections.Generic;
using PixelWizard.Core.Interfaces;
using Xunit;

namespace PixelWizard.Tests.Capture;

public class HoldbackTrackerTests
{
    private static (HoldbackTracker T, List<bool> Events) Make()
    {
        var t = new HoldbackTracker();
        var ev = new List<bool>();
        t.WithholdingChanged += ev.Add;
        return (t, ev);
    }

    [Fact]
    public void StartsNotWithholding_AndZeroDoesNotRaise()
    {
        var (t, ev) = Make();
        t.Update(0);
        Assert.False(t.IsWithholdingFrames);
        Assert.Equal(0, t.UnresolvedExclusionCount);
        Assert.Empty(ev);
    }

    [Fact]
    public void RisingEdge_RaisesTrueOnce()
    {
        var (t, ev) = Make();
        t.Update(1);
        Assert.True(t.IsWithholdingFrames);
        Assert.Equal(1, t.UnresolvedExclusionCount);
        Assert.Equal(new[] { true }, ev);
    }

    [Fact]
    public void RepeatedSameState_RaisesNothingMore()
    {
        var (t, ev) = Make();
        t.Update(1); t.Update(1); t.Update(1);
        Assert.Single(ev);
    }

    [Fact]
    public void CountChangeWhileWithholding_UpdatesCountWithoutEvent()
    {
        var (t, ev) = Make();
        t.Update(1); t.Update(3);
        Assert.Equal(3, t.UnresolvedExclusionCount);
        Assert.Equal(new[] { true }, ev);
    }

    [Fact]
    public void FallingEdge_RaisesFalseOnce()
    {
        var (t, ev) = Make();
        t.Update(2); t.Update(0); t.Update(0);
        Assert.False(t.IsWithholdingFrames);
        Assert.Equal(new[] { true, false }, ev);
    }

    [Fact]
    public void EachEdgeRaises_AcrossCycles()
    {
        var (t, ev) = Make();
        t.Update(1); t.Update(0); t.Update(1); t.Update(0);
        Assert.Equal(new[] { true, false, true, false }, ev);
    }

    [Fact]
    public void NegativeCountIsTreatedAsZero_AndThrowingListenerIsContained()
    {
        var t = new HoldbackTracker();
        t.WithholdingChanged += _ => throw new System.InvalidOperationException();
        t.Update(1);
        t.Update(-5);
        Assert.False(t.IsWithholdingFrames);
        Assert.Equal(0, t.UnresolvedExclusionCount);
    }
}
