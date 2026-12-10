namespace PixelWizard.Core.Timeline;

/// <summary>Append-only per-peer record of a session. There is deliberately no edit or remove API.</summary>
public interface ISessionTimeline
{
    Guid SessionId { get; }

    SessionEvent Append(
        SessionEventSource source,
        SessionEventKind kind,
        SessionEventSeverity severity,
        SessionEventSensitivity sensitivity,
        string message,
        IReadOnlyDictionary<string, string>? fields = null);

    IReadOnlyList<SessionEvent> Snapshot();

    /// <summary>Events dropped from memory because the bound was reached.</summary>
    long DroppedCount { get; }

    event Action<SessionEvent>? Appended;
}
