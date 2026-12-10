using System.Diagnostics;

namespace PixelWizard.Core.Timeline;

public sealed class SessionTimeline : ISessionTimeline
{
    private static readonly IReadOnlyDictionary<string, string> NoFields =
        new Dictionary<string, string>();

    private readonly object _gate = new();
    private readonly Queue<SessionEvent> _events = new();
    private readonly TimeProvider _time;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly int _max;
    private readonly int _maxText;
    private long _seq;
    private long _dropped;
    private Action<SessionEvent>? _appended;

    public SessionTimeline(TimelineOptions? options = null, TimeProvider? timeProvider = null, Guid? sessionId = null)
    {
        options ??= new TimelineOptions();
        _max = options.MaxEventsInMemory;
        _maxText = Math.Max(0, options.MaxTextLength);
        _time = timeProvider ?? TimeProvider.System;
        SessionId = sessionId ?? Guid.NewGuid();
    }

    public Guid SessionId { get; }

    public long DroppedCount => Interlocked.Read(ref _dropped);

    public event Action<SessionEvent>? Appended
    {
        add { lock (_gate) _appended += value; }
        remove { lock (_gate) _appended -= value; }
    }

    public SessionEvent Append(
        SessionEventSource source,
        SessionEventKind kind,
        SessionEventSeverity severity,
        SessionEventSensitivity sensitivity,
        string message,
        IReadOnlyDictionary<string, string>? fields = null)
    {
        var msg = Truncate(message ?? "");
        IReadOnlyDictionary<string, string> copy = NoFields;
        if (fields is { Count: > 0 })
        {
            var d = new Dictionary<string, string>(fields.Count);
            foreach (var kv in fields) d[Truncate(kv.Key ?? "")] = Truncate(kv.Value ?? "");
            copy = d;
        }

        // Handlers run under the lock so a persistence sink sees events in Seq order.
        // Each handler is isolated; none can throw into the caller.
        lock (_gate)
        {
            var e = new SessionEvent(++_seq, _time.GetUtcNow(), _clock.Elapsed, source, kind, severity, sensitivity, msg, copy);
            _events.Enqueue(e);
            while (_events.Count > _max)
            {
                _events.Dequeue();
                Interlocked.Increment(ref _dropped);
            }
            var handlers = _appended;
            if (handlers != null)
            {
                foreach (var h in handlers.GetInvocationList())
                {
                    try { ((Action<SessionEvent>)h)(e); } catch { }
                }
            }
            return e;
        }
    }

    public IReadOnlyList<SessionEvent> Snapshot()
    {
        lock (_gate) return _events.ToArray();
    }

    private string Truncate(string s) => s.Length <= _maxText ? s : s.Substring(0, _maxText);
}
