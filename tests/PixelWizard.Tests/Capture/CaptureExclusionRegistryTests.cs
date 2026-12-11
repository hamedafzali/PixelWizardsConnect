using PixelWizard.Core.Interfaces;
using Xunit;

namespace PixelWizard.Tests.Capture;

public class CaptureExclusionRegistryTests
{
    [Fact]
    public void Register_AddsDistinctSortedNumbers_AndBumpsVersion()
    {
        var r = new CaptureExclusionRegistry();
        var a = new object(); var b = new object(); var c = new object();
        int v0 = r.Version;
        r.Register(a, 42); r.Register(b, 7); r.Register(c, 42);
        Assert.Equal(new long[] { 7, 42 }, r.Snapshot());
        Assert.True(r.Version > v0);
    }

    [Fact]
    public void Register_SameValueAgain_DoesNotBumpVersion()
    {
        var r = new CaptureExclusionRegistry();
        var a = new object();
        r.Register(a, 5);
        int v = r.Version;
        r.Register(a, 5);
        Assert.Equal(v, r.Version);
    }

    [Fact]
    public void Register_ReplacesOwnersPreviousNumber()
    {
        var r = new CaptureExclusionRegistry();
        var a = new object();
        r.Register(a, 5); r.Register(a, 6);
        Assert.Equal(new long[] { 6 }, r.Snapshot());
    }

    [Fact]
    public void Register_NonPositive_RemovesAndIsNotAdded()
    {
        var r = new CaptureExclusionRegistry();
        var a = new object();
        r.Register(a, -1);
        Assert.Empty(r.Snapshot());
        r.Register(a, 9); r.Register(a, 0);
        Assert.Empty(r.Snapshot());
    }

    [Fact]
    public void Unregister_RemovesOnlyThatOwner_AndUnknownOwnerIsNoOp()
    {
        var r = new CaptureExclusionRegistry();
        var a = new object(); var b = new object();
        r.Register(a, 1); r.Register(b, 2);
        r.Unregister(a);
        int v = r.Version;
        r.Unregister(a); r.Unregister(new object());
        Assert.Equal(v, r.Version);
        Assert.Equal(new long[] { 2 }, r.Snapshot());
    }

    [Fact]
    public void Owners_AreComparedByReference()
    {
        var r = new CaptureExclusionRegistry();
        r.Register(new object(), 1);
        r.Register(new object(), 2);
        Assert.Equal(2, r.Snapshot().Count);
    }
}
