namespace PixelWizard.Core.Timeline;

public enum SessionEventSource { Host, Viewer, System, Ai }

public enum SessionEventSeverity { Info, Warning, Error }

/// <summary>Drives redaction: Secret content must never reach disk or an export.</summary>
public enum SessionEventSensitivity { Public, Personal, Secret }

public enum SessionEventKind
{
    SessionStarted,
    Connected,
    Disconnected,
    HelloAccepted,
    HelloRejected,
    HandshakeVerified,
    HandshakeRejected,
    ConsentRequested,
    ConsentGranted,
    ConsentDenied,
    Approved,
    MediaPathSelected,
    TransportError,
    HandlerError,
    AnnotationAdded,
    AnnotationRemoved,
    AnnotationsCleared,
    FreezeChanged,
    BookmarkAdded,
    BookmarkUpdated,
    BookmarkRemoved,
    CollaborationMessageRejected,
    /// <summary>The host hid or showed the helper's drawings on its own screen (local only; the shared board is unchanged).</summary>
    OverlayVisibilityChanged,
    /// <summary>A shared marker (message 101) added by either peer; logged on both timelines with the same id.</summary>
    TimelineMarker,
    AiConsentRequested,
    AiConsentGranted,
    AiConsentDenied,
    AiConsentRevoked,
    /// <summary>Host: the exact redacted text that left the host (ADR-002 B4).</summary>
    AiContextSent,
    /// <summary>Viewer: one model call (provider, scope, bytes, redaction count, latency, outcome). Never the prompt or the answer.</summary>
    AiInvocation,
    /// <summary>The viewer shared a post-session summary with the host (explicit action only).</summary>
    AiSummaryShared,
    /// <summary>An AI message was malformed, out of order or arrived without consent, and was dropped.</summary>
    AiMessageRejected,
    /// <summary>The adaptive quality ladder moved the host to another rung (old rung, new rung, direction, reason). Never starts or stops the session.</summary>
    QualityChanged,
    /// <summary>The link failed mid-session (network change). Media, input and AI stop; recovery may follow (P7.2).</summary>
    LinkLost,
    /// <summary>The transport began rebuilding the link inside its recovery window.</summary>
    RecoveryStarted,
    /// <summary>A rebuilt link is up. On the host it is a new transport: nothing flows until the host approves again.</summary>
    Recovered,
    /// <summary>Recovery ended without a link (window expired or rejoin rejected); the session ends.</summary>
    RecoveryFailed,
    /// <summary>Sharing paused because an overlay or badge window could not be excluded yet (fail closed). Fields: the unresolved count only. Informational.</summary>
    CaptureWithheld,
    /// <summary>Sharing resumed: every overlay and badge window is excluded again. Informational.</summary>
    CaptureResumed,
}

/// <summary>One immutable entry in a session timeline.</summary>
public sealed record SessionEvent(
    long Seq,
    DateTimeOffset UtcTime,
    TimeSpan MonotonicOffset,
    SessionEventSource Source,
    SessionEventKind Kind,
    SessionEventSeverity Severity,
    SessionEventSensitivity Sensitivity,
    string Message,
    IReadOnlyDictionary<string, string> Fields);
