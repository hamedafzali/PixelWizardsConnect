using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PixelWizard.Core.Ai;
using PixelWizard.Core.Timeline;
using PixelWizard.Protocol;

namespace PixelWizard.Session;

/// <summary>
/// Host-side egress of AI context (ADR-002 B4/B5). This is the ONLY code that sends AiContext (113), and the only
/// source it reads is the host's own <see cref="ISessionTimeline"/>. It has no access to input, the clipboard, the
/// screen or any capture type, and the host never sends ScreenText.
///
/// Rules, each pinned by a test:
///  * Sends only while the host's consent allows Timeline, and the session is approved, connected and AI-negotiated
///    (<c>canSend</c>). The consent grant token and <c>Allows</c> are re-checked immediately before the log entry and
///    again immediately before the transport send, so a revoke that lands mid-cycle prevents the send.
///  * Eligible events: Secret is skipped. Personal contributes kind and UTC time only. Public contributes kind, time
///    and Message, never Fields. Events of kind Ai*, TimelineMarker and Bookmark* are never included, so the AI's own
///    traffic and the participants' notes are not fed back.
///  * The whole text goes through the redactor (fail-closed by default) before it is measured, logged or sent.
///  * An AiContextSent timeline entry holding the exact text (in parts, see AiAuditText) is written BEFORE each send.
///  * On grant: one snapshot of the newest events that fit in 64 KiB after redaction (oldest lines dropped first,
///    never cutting mid-line). Then increments of new eligible events, at most once per <see cref="Interval"/>;
///    nothing is sent when nothing is new.
///  * Stops, and clears its cursor, on revoke, reset or disconnect (any consent change away from granted).
/// </summary>
internal sealed class HostAiContextPublisher : IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    private const int MaxBytes = AiContextMessage.MaxTextBytes;
    private static readonly UTF8Encoding Utf8 = new(false);

    private readonly ISessionTimeline _timeline;
    private readonly AiConsent _consent;
    private readonly IAiContextRedactor _redactor;
    private readonly TimeProvider _time;
    private readonly Func<bool> _canSend;
    private readonly Func<NetworkMessage, Task> _send;
    private readonly object _gate = new();

    private ITimer? _timer;
    private CancellationToken _token; // the grant this run belongs to; cancelled on every exit from Granted
    private bool _running;
    private bool _busy;
    private long _lastSeq;
    private uint _seq;

    public HostAiContextPublisher(ISessionTimeline timeline, AiConsent consent, IAiContextRedactor redactor, TimeProvider time,
        Func<bool> canSend, Func<NetworkMessage, Task> send)
    {
        _timeline = timeline;
        _consent = consent;
        _redactor = redactor;
        _time = time;
        _canSend = canSend;
        _send = send;
        // Any change away from a Timeline grant stops publishing before anything else can run.
        _consent.Changed += _ => { if (!_consent.Allows(AiScopes.Timeline)) Stop(); };
    }

    /// <summary>Begins publishing for the current grant: the snapshot now, increments on the timer. No-op unless allowed.</summary>
    public void Start()
    {
        lock (_gate)
        {
            StopLocked();
            if (!_consent.Allows(AiScopes.Timeline) || !_canSend()) return;
            _token = _consent.GrantToken;
            _running = true;
            _lastSeq = 0;
            _seq = 0;
        }
        Cycle();
        lock (_gate)
        {
            if (_running) _timer = _time.CreateTimer(_ => Cycle(), null, Interval, Interval);
        }
    }

    public void Stop()
    {
        lock (_gate) StopLocked();
    }

    private void StopLocked()
    {
        _running = false;
        _lastSeq = 0;
        _seq = 0;
        var t = _timer;
        _timer = null;
        try { t?.Dispose(); } catch { }
    }

    public void Dispose() => Stop();

    private bool StillAllowed()
    {
        lock (_gate)
        {
            if (!_running) return false;
            if (_token.IsCancellationRequested || _consent.GrantToken != _token) return false;
        }
        return _consent.Allows(AiScopes.Timeline) && _canSend();
    }

    // One snapshot or increment. Overlapping ticks are skipped rather than queued.
    private void Cycle()
    {
        long after;
        bool first;
        lock (_gate)
        {
            if (!_running || _busy) return;
            _busy = true;
            after = _lastSeq;
            first = _seq == 0 && after == 0;
        }
        try { RunCycle(after, first); }
        catch (Exception ex)
        {
            AiLog.Append(_timeline, SessionEventSource.Host, SessionEventKind.AiMessageRejected, SessionEventSeverity.Warning,
                SessionEventSensitivity.Public, "AI context not sent", new Dictionary<string, string>
                { ["type"] = nameof(MessageType.AiContext), ["reason"] = "internal error: " + ex.GetType().Name });
        }
        finally { lock (_gate) _busy = false; }
    }

    private void RunCycle(long after, bool snapshot)
    {
        if (!StillAllowed()) { Stop(); return; }

        var lines = new List<string>();
        long maxSeq = after;
        foreach (var e in _timeline.Snapshot())
        {
            if (e.Seq <= after) continue;
            if (e.Seq > maxSeq) maxSeq = e.Seq;
            var line = Line(e);
            if (line != null) lines.Add(line);
        }

        if (lines.Count == 0) { Advance(maxSeq); return; }

        AiRedactionResult result;
        try { result = Fit(lines); }
        catch
        {
            // Fail closed: if redaction cannot run, nothing leaves. These events are dropped, not retried forever.
            Advance(maxSeq);
            AiLog.Append(_timeline, SessionEventSource.Host, SessionEventKind.AiMessageRejected, SessionEventSeverity.Warning,
                SessionEventSensitivity.Public, "AI context not sent", new Dictionary<string, string>
                { ["type"] = nameof(MessageType.AiContext), ["reason"] = "redaction failed" });
            return;
        }
        if (result.Text.Length == 0) { Advance(maxSeq); return; }

        if (!StillAllowed()) { Stop(); return; }

        uint seq;
        lock (_gate) seq = ++_seq;
        int redactions = Math.Min(result.Total, ushort.MaxValue);
        int bytes = Utf8.GetByteCount(result.Text);

        // The audit entry comes first and holds exactly what is about to be sent.
        // The text is stored in parts (AiAuditText) so the timeline's per-field limit cannot shorten it.
        var auditFields = new Dictionary<string, string>
        {
            ["seq"] = seq.ToString(CultureInfo.InvariantCulture),
            ["scope"] = AiScopes.Timeline.ToString(),
            ["bytes"] = bytes.ToString(CultureInfo.InvariantCulture),
            ["redactions"] = redactions.ToString(CultureInfo.InvariantCulture),
        };
        AiAuditText.Write(result.Text, auditFields);
        AiLog.Append(_timeline, SessionEventSource.Host, SessionEventKind.AiContextSent, SessionEventSeverity.Info,
            SessionEventSensitivity.Personal, "AI context sent", auditFields);

        // Last chance: the grant may have ended while the text was built and logged.
        if (!StillAllowed())
        {
            Stop();
            AiLog.Append(_timeline, SessionEventSource.Host, SessionEventKind.AiMessageRejected, SessionEventSeverity.Warning,
                SessionEventSensitivity.Public, "AI context not sent", new Dictionary<string, string>
                {
                    ["type"] = nameof(MessageType.AiContext), ["reason"] = "consent ended before send",
                    ["seq"] = seq.ToString(CultureInfo.InvariantCulture),
                });
            return;
        }

        byte[] data = new AiContextMessage { Scope = (byte)AiScopes.Timeline, Seq = seq, RedactionCount = (ushort)redactions, Text = result.Text }.Serialize();
        Advance(maxSeq);
        try { _send(new NetworkMessage { Type = MessageType.AiContext, Data = data }).GetAwaiter().GetResult(); }
        catch { /* the transport reports its own errors */ }
    }

    private void Advance(long maxSeq)
    {
        lock (_gate) { if (_running && maxSeq > _lastSeq) _lastSeq = maxSeq; }
    }

    /// <summary>Redacts the lines and trims the oldest ones until the redacted text fits. Throws if the redactor does.</summary>
    private AiRedactionResult Fit(List<string> lines)
    {
        // Cheap pre-trim on raw size; the loop below handles redaction changing the length.
        int start = 0;
        long raw = 0;
        var sizes = new int[lines.Count];
        for (int i = 0; i < lines.Count; i++) { sizes[i] = Utf8.GetByteCount(lines[i]) + 1; raw += sizes[i]; }
        while (start < lines.Count && raw > MaxBytes) raw -= sizes[start++];

        while (start < lines.Count)
        {
            var r = _redactor.Redact(string.Join("\n", lines.GetRange(start, lines.Count - start)));
            int bytes = Utf8.GetByteCount(r.Text);
            if (bytes <= MaxBytes) return r;
            long excess = bytes - MaxBytes;
            do { excess -= sizes[start++]; } while (excess > 0 && start < lines.Count);
        }
        return new AiRedactionResult("", new Dictionary<string, int>());
    }

    // The single place that decides what a timeline event contributes. Returns null for "do not include".
    internal static string? Line(SessionEvent e)
    {
        if (e.Sensitivity == SessionEventSensitivity.Secret) return null;
        var name = e.Kind.ToString();
        if (name.StartsWith("Ai", StringComparison.Ordinal) || name.StartsWith("Bookmark", StringComparison.Ordinal)
            || e.Kind == SessionEventKind.TimelineMarker) return null;

        string head = e.UtcTime.UtcDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " " + name;
        if (e.Sensitivity != SessionEventSensitivity.Public || string.IsNullOrWhiteSpace(e.Message)) return head;
        return head + ": " + e.Message.Replace('\r', ' ').Replace('\n', ' ');
    }
}
