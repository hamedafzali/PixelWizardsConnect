using System;
using System.Collections.Generic;
using System.Globalization;
using PixelWizard.Core.Interfaces;
using PixelWizard.Core.Timeline;

namespace PixelWizard.Session;

// P7.5: purely informational view of the capture's fail-closed holdback. Nothing here approves, starts or stops
// anything, sends anything to the viewer, or produces a frame; it only mirrors state onto the timeline and the UI.
public sealed partial class HostSession
{
    private readonly object _holdbackGate = new();
    private ICaptureHoldbackStatus? _holdbackSource;
    private volatile bool _captureWithheld;

    /// <summary>True while the attached capture withholds frames because an overlay or badge window could not be excluded yet.</summary>
    public bool IsCaptureWithheld => _captureWithheld;

    /// <summary>Raised on each change of <see cref="IsCaptureWithheld"/> (possibly on the capture thread). Informational only.</summary>
    public event Action<bool>? CaptureWithheldChanged;

    /// <summary>
    /// Starts mirroring <paramref name="capture"/>'s holdback state when it implements <see cref="ICaptureHoldbackStatus"/>;
    /// any other capture (or null) is ignored. Replaces a previously attached source.
    /// </summary>
    public void AttachCapture(object? capture)
    {
        DetachCapture();
        if (capture is not ICaptureHoldbackStatus source) return;
        lock (_holdbackGate)
        {
            _holdbackSource = source;
            source.WithholdingChanged += OnWithholdingChanged;
        }
        // A holdback that began before attachment is reported once, so the timeline and UI are never behind.
        if (source.IsWithholdingFrames) OnWithholdingChanged(true);
    }

    /// <summary>Stops listening to the capture. Safe to call repeatedly.</summary>
    public void DetachCapture()
    {
        lock (_holdbackGate)
        {
            if (_holdbackSource != null) _holdbackSource.WithholdingChanged -= OnWithholdingChanged;
            _holdbackSource = null;
        }
        _captureWithheld = false;
    }

    private void OnWithholdingChanged(bool withheld)
    {
        ICaptureHoldbackStatus? src;
        lock (_holdbackGate) src = _holdbackSource;
        if (src == null) return; // detached: a late event changes nothing
        if (_captureWithheld == withheld) return;
        _captureWithheld = withheld;
        // The count only: never window titles or numbers.
        var fields = new Dictionary<string, string>
        {
            ["unresolved"] = src.UnresolvedExclusionCount.ToString(CultureInfo.InvariantCulture),
        };
        Log(SessionEventSource.Host,
            withheld ? SessionEventKind.CaptureWithheld : SessionEventKind.CaptureResumed,
            withheld ? SessionEventSeverity.Warning : SessionEventSeverity.Info,
            SessionEventSensitivity.Public,
            withheld ? "Sharing paused: an overlay or badge window could not be excluded yet"
                     : "Sharing resumed: overlay and badge windows are excluded",
            fields);
        try { CaptureWithheldChanged?.Invoke(withheld); } catch { }
    }
}
