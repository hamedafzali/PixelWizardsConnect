using PixelWizard.AvaloniaClient.Platform;
using PixelWizard.Core.Interfaces;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

public class CaptureExclusionBinderTests
{
    [Fact]
    public void ValidNsWindow_IsRegisteredByItsWindowNumber()
    {
        var reg = new CaptureExclusionRegistry();
        var owner = new object();
        bool ok = CaptureExclusionBinder.TryRegister(owner, (IntPtr)1, "NSWindow", reg, _ => 4242);
        Assert.True(ok);
        Assert.Equal(new long[] { 4242 }, reg.Snapshot());
    }

    [Theory]
    [InlineData(0, "NSWindow")]
    [InlineData(1, "HWND")]
    [InlineData(1, null)]
    public void MissingHandleOrWrongKind_IsNotRegistered_AndWarns(int handle, string? descriptor)
    {
        var reg = new CaptureExclusionRegistry();
        var warnings = new List<string>();
        Assert.False(CaptureExclusionBinder.TryRegister(new object(), (IntPtr)handle, descriptor, reg, _ => 5, warnings.Add));
        Assert.Empty(reg.Snapshot());
        Assert.Single(warnings);
    }

    [Fact]
    public void WindowNumberNotYetAssigned_IsNotRegistered_AndWarns()
    {
        var reg = new CaptureExclusionRegistry();
        var warnings = new List<string>();
        Assert.False(CaptureExclusionBinder.TryRegister(new object(), (IntPtr)1, "NSWindow", reg, _ => -1, warnings.Add));
        Assert.Empty(reg.Snapshot());
        Assert.Single(warnings);
    }

    [Fact]
    public void NativeCallThrowing_IsContained_AndWarns()
    {
        var reg = new CaptureExclusionRegistry();
        var warnings = new List<string>();
        Assert.False(CaptureExclusionBinder.TryRegister(new object(), (IntPtr)1, "NSWindow", reg,
            _ => throw new EntryPointNotFoundException(), warnings.Add));
        Assert.Single(warnings);
    }
}
