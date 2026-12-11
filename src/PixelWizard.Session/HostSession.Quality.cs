using System;
using System.Collections.Generic;
using System.Threading;
using PixelWizard.Core.Interfaces;
using PixelWizard.Core.Media;
using PixelWizard.Core.Models;
using PixelWizard.Core.Timeline;
using PixelWizard.Protocol;

namespace PixelWizard.Session;

/// <summary>
/// P7.1 adaptive quality for the host. Once per second while the viewer is approved and the link is up, the
/// transport's <see cref="ILinkTelemetry"/> is read and fed to a <see cref="QualityLadder"/>; a step moves the
/// H.264 pipeline to the new rung, or, on the bottom rung of the default ladder, hands the picture to the
/// media-jpeg path (and back up again) without ending the session or asking for consent again.
///
/// Safety: this code never calls Approve/Disconnect, never touches consent, starts only from <see cref="Approve"/>
/// (after the host allowed the viewer), and stops on Connected (a new viewer starts unapproved), Disconnected,
/// Disconnect and Dispose. A transport without telemetry (TCP) never adapts. The ladder sees time as whole sample
/// ticks (1 s each), so tests drive it with a manual <see cref="TimeProvider"/>.
/// </summary>
public sealed partial class HostSession
{
    /// <summary>How often the link is sampled.</summary>
    public static readonly TimeSpan QualitySampleInterval = TimeSpan.FromSeconds(1);

    private readonly TimeProvider _qualityTime;
    private readonly object _qLock = new();
    private QualityLadder? _ladder;
    private volatile QualityRung? _rung;
    private ITimer? _qTimer;
    private ILinkTelemetry? _qTelemetry;
    private long _qTick;
    private bool _h264Broken;
    private int _fullFrameRequested;
    private LinkQualitySnapshot? _linkQuality;

    /// <summary>
    /// Where link measurements come from. Defaults to the transport when it implements <see cref="ILinkTelemetry"/>
    /// (WebRTC); tests inject a fake. Set before <see cref="Approve"/>. Null means the session never adapts.
    /// </summary>
    public ILinkTelemetry? LinkTelemetry { get; set; }

    /// <summary>The rung in use, or null before approval, after disconnect, or when the session does not adapt.</summary>
    public QualityRung? CurrentRung => _rung;

    /// <summary>Display-only snapshot of the media link. Never used for a consent or safety decision.</summary>
    public LinkQualitySnapshot LinkQuality { get { lock (_qLock) return _linkQuality ??= LinkQualitySnapshot.Unknown(TransportName()); } }

    /// <summary>Raised (on a timer thread) when <see cref="LinkQuality"/> changed.</summary>
    public event Action<LinkQualitySnapshot>? LinkQualityChanged;

    /// <summary>Raised (old rung, new rung, reason) after each rung change, once the pipeline or path was switched.</summary>
    public event Action<QualityRung, QualityRung, string>? QualityRungChanged;

    /// <summary>
    /// True once after the picture moved from H.264 to media-jpeg: the JPEG capture loop must send a full frame
    /// first, because the viewer has no JPEG base picture to apply deltas to. Called from the capture thread.
    /// </summary>
    public bool TakeFullFrameRequest() => Interlocked.Exchange(ref _fullFrameRequested, 0) != 0;

    /// <summary>
    /// The JPEG capture settings to use now: the host's chosen preset, lowered (never raised) to the current
    /// JPEG rung's rate and quality. Unchanged while the H.264 track carries the picture. JPEG frames are not
    /// resolution-scaled: the capture sends the full screen, and a delta stream needs a fixed size.
    /// </summary>
    public StreamingSettings AdaptJpegSettings(StreamingSettings preset)
    {
        var r = _rung;
        if (r is not { Jpeg: true }) return preset;
        return preset with { Fps = Math.Min(preset.Fps, r.Fps), JpegQuality = Math.Min(preset.JpegQuality, r.JpegQuality) };
    }

    private string TransportName() => (LinkTelemetry ?? _transport as ILinkTelemetry)?.TransportName
        ?? (_transport is IVideoTrackTransport ? "webrtc" : _transport is ITcpSessionTransport ? "tcp" : "websocket");

    // On the H.264 track the viewer sees the picture at the rung's scale, so its pixel coordinates are in that smaller
    // space; the host's input injector works in screen pixels. Read without a lock: input must not wait for a switch.
    private double InputScale => VideoActive && _rung is { Jpeg: false, Scale: < 1 } r ? r.Scale : 1.0;

    private static int ToHost(int v, double scale) => (int)Math.Round(v / scale);

    private MouseMoveMessage ToHostSpace(MouseMoveMessage m)
    {
        double s = InputScale;
        if (s < 1) { m.X = ToHost(m.X, s); m.Y = ToHost(m.Y, s); }
        return m;
    }

    private MouseClickMessage ToHostSpace(MouseClickMessage m)
    {
        double s = InputScale;
        if (s < 1) { m.X = ToHost(m.X, s); m.Y = ToHost(m.Y, s); }
        return m;
    }

    private MouseWheelMessage ToHostSpace(MouseWheelMessage m)
    {
        double s = InputScale;
        if (s < 1) { m.X = ToHost(m.X, s); m.Y = ToHost(m.Y, s); }
        return m;
    }

    private void ResetQuality() => StopQuality();

    /// <summary>Called only from <see cref="Approve"/>, after consent. Starts a fresh ladder and the sampling timer.</summary>
    private void StartQuality()
    {
        LinkQualitySnapshot? changed;
        lock (_qLock)
        {
            if (!IsApproved) return;
            StopQualityLocked();
            var telemetry = LinkTelemetry ?? _transport as ILinkTelemetry;
            _qTelemetry = telemetry;
            // H.264 running: the full ladder, ending in media-jpeg. Otherwise the session is on media-jpeg from the start.
            _ladder = new QualityLadder(VideoActive ? QualityLadder.DefaultRungs : QualityLadder.JpegOnlyRungs);
            _ladder.Reset();
            _rung = telemetry == null ? null : _ladder.Current;
            _h264Broken = false;
            _qTick = 0;
            changed = PublishLocked(null);
            if (telemetry != null)
                _qTimer = _qualityTime.CreateTimer(_ => QualityTick(), null, QualitySampleInterval, QualitySampleInterval);
        }
        if (changed != null) LinkQualityChanged?.Invoke(changed);
    }

    private void StopQuality()
    {
        LinkQualitySnapshot? changed;
        lock (_qLock)
        {
            StopQualityLocked();
            changed = PublishLocked(null);
        }
        if (changed != null) LinkQualityChanged?.Invoke(changed);
    }

    private void StopQualityLocked()
    {
        var t = _qTimer; _qTimer = null;
        try { t?.Dispose(); } catch { }
        _ladder = null;
        _rung = null;
        _qTelemetry = null;
        _h264Broken = false;
    }

    private void QualityTick()
    {
        LinkQualitySnapshot? changed;
        (QualityRung From, QualityRung To, string Reason)? moved = null;
        lock (_qLock)
        {
            var ladder = _ladder; var telemetry = _qTelemetry; var current = _rung;
            // Not approved or link down: nothing is measured and nothing changes (also covers a tick queued before a stop).
            if (ladder == null || telemetry == null || current == null || !IsApproved) return;
            LinkMeasurement m;
            try { m = telemetry.TakeMeasurement(); } catch { return; }
            _qTick++;
            var decision = ladder.Observe(new LinkSample(TimeSpan.FromTicks(QualitySampleInterval.Ticks * _qTick), m.RttMs, m.LossFraction, m.Backpressured));
            if (decision.Change != LadderChange.None && !_h264Broken && MoveTo(decision, current))
                moved = (current, decision.Rung, decision.Reason);
            changed = PublishLocked(m);
        }
        if (moved is { } mv) QualityRungChanged?.Invoke(mv.From, mv.To, mv.Reason);
        if (changed != null) LinkQualityChanged?.Invoke(changed);
    }

    /// <summary>Applies the ladder's decision to the running pipeline or media path. Called with <see cref="_qLock"/> held.</summary>
    private bool MoveTo(QualityDecision decision, QualityRung from)
    {
        var to = decision.Rung;
        if (!from.Jpeg && to.Jpeg)
        {
            // Bottom rung: stop the H.264 track pipeline; the JPEG capture loop (gated on VideoActive) takes over.
            StopVideo();
            Interlocked.Exchange(ref _fullFrameRequested, 1);
        }
        else if (from.Jpeg && !to.Jpeg)
        {
            // Back up from media-jpeg: a new pipeline, whose encoder opens with an IDR, then the rung.
            StartVideoIfAgreed();
            if (!_videoActive)
            {
                _h264Broken = true;
                Log(SessionEventSource.Host, SessionEventKind.QualityChanged, SessionEventSeverity.Warning, SessionEventSensitivity.Public,
                    "Quality ladder could not return to H.264; staying on media-jpeg",
                    new Dictionary<string, string> { ["from"] = from.Name, ["path"] = "jpeg", ["reason"] = VideoFallbackReason ?? "pipeline did not start" });
                return false;
            }
            (_video as IQualityAdaptable)?.Apply(to);
        }
        else if (!to.Jpeg)
        {
            (_video as IQualityAdaptable)?.Apply(to);
        }
        _rung = to;
        Log(SessionEventSource.Host, SessionEventKind.QualityChanged, SessionEventSeverity.Info, SessionEventSensitivity.Public,
            $"Quality {(decision.Change == LadderChange.Down ? "lowered" : "raised")}: {from.Name} to {to.Name}",
            new Dictionary<string, string>
            {
                ["from"] = from.Name,
                ["to"] = to.Name,
                ["direction"] = decision.Change == LadderChange.Down ? "down" : "up",
                ["path"] = to.Jpeg ? "jpeg" : "h264",
                ["reason"] = decision.Reason,
            });
        return true;
    }

    /// <summary>Recomputes the snapshot; returns it when it differs from the last one. Called with <see cref="_qLock"/> held.</summary>
    private LinkQualitySnapshot? PublishLocked(LinkMeasurement? m)
    {
        LinkQualitySnapshot next;
        if (_ladder == null || !IsApproved)
            next = LinkQualitySnapshot.Unknown(TransportName());
        else
        {
            var path = VideoActive ? MediaPath.H264 : MediaPath.Jpeg;
            var rung = _rung;
            var health = rung == null || rung.Index == 0 ? LinkHealth.Good
                : rung.Index == _ladder.Rungs.Count - 1 ? LinkHealth.Poor
                : LinkHealth.Degraded;
            next = new LinkQualitySnapshot(TransportName(), path, m?.RttMs, m?.LossFraction, rung, health);
        }
        if (next == _linkQuality) return null;
        _linkQuality = next;
        return next;
    }
}
