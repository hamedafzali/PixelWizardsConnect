using PixelWizard.AvaloniaClient.Overlay;
using PixelWizard.Core.Collaboration;
using PixelWizard.Core.Timeline;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

public class OverlayWindowGuardTests
{
    private sealed class FakeNative : IOverlayWindowNative
    {
        public readonly List<string> Calls = new();
        public bool ClickThroughResult = true, ExcludeResult = true, Throw;
        public bool ApplyClickThrough(IntPtr h) { Calls.Add("click-through"); if (Throw) throw new InvalidOperationException(); return ClickThroughResult; }
        public bool ExcludeFromCapture(IntPtr h) { Calls.Add("exclude"); if (Throw) throw new InvalidOperationException(); return ExcludeResult; }
    }

    private static readonly IntPtr Handle = new(1234);

    [Fact]
    public void AppliesBothProtectionsAndAllowsShowing()
    {
        var native = new FakeNative(); var warnings = new List<string>();
        Assert.True(new OverlayWindowGuard(native, warnings.Add).PrepareBeforeShow(Handle));
        Assert.Equal(new[] { "click-through", "exclude" }, native.Calls);
        Assert.Empty(warnings);
    }

    [Fact]
    public void CaptureExclusionFailureWarnsButStillAllowsShowing()
    {
        var native = new FakeNative { ExcludeResult = false }; var warnings = new List<string>();
        Assert.True(new OverlayWindowGuard(native, warnings.Add).PrepareBeforeShow(Handle));
        Assert.Contains("screen capture", Assert.Single(warnings));
    }

    [Fact]
    public void ClickThroughFailureRefusesToShow()
    {
        var native = new FakeNative { ClickThroughResult = false }; var warnings = new List<string>();
        Assert.False(new OverlayWindowGuard(native, warnings.Add).PrepareBeforeShow(Handle));
        Assert.Contains(warnings, w => w.Contains("click-through"));
    }

    [Fact]
    public void NativeExceptionsCountAsFailure()
    {
        var native = new FakeNative { Throw = true }; var warnings = new List<string>();
        Assert.False(new OverlayWindowGuard(native, warnings.Add).PrepareBeforeShow(Handle));
        Assert.Equal(2, warnings.Count);
    }

    [Fact]
    public void WarningsLandOnTheSessionTimelineAsWarnings()
    {
        var session = new HostOverlayModelTests.FakeSession();
        var model = new HostOverlayModel();
        model.Attach(session);
        new OverlayWindowGuard(new FakeNative { ExcludeResult = false }, model.LogWarning).PrepareBeforeShow(Handle);
        var e = Assert.Single(session.Timeline.Snapshot(), x => x.Severity == SessionEventSeverity.Warning);
        Assert.Equal(SessionEventSource.Host, e.Source);
    }

    [Fact]
    public void NoOverlayIsBuiltWhileTheConsentDialogIsOpen()
    {
        var session = new HostOverlayModelTests.FakeSession();
        var model = new HostOverlayModel();
        model.Attach(session);
        session.Annotations.Add(new Annotation(Guid.NewGuid(), ParticipantRole.Viewer, new FrameRef(0, FrameRefKind.SequenceNumber, 1),
            AnnotationShape.Stroke, 0, 3, null, new[] { (0.1f, 0.1f), (0.2f, 0.2f) }, ""), ParticipantRole.Viewer);
        var screens = new[] { new ScreenRect(0, 0, 100, 100) };
        bool open = true;
        model.IsConsentOpen = () => open;
        Assert.Empty(model.Build(screens));
        open = false;
        Assert.Single(model.Build(screens));
    }
}
