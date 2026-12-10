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
