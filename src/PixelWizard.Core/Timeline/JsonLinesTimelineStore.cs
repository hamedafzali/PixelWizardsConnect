using System.Text.Json;

namespace PixelWizard.Core.Timeline;

/// <summary>
/// Optional local persistence: one JSON Lines file per session, redacted before writing.
/// IO failures are counted, never thrown. Local only; nothing is uploaded.
/// </summary>
public sealed class JsonLinesTimelineStore
{
    private readonly string _dir;
    private readonly ITimelineRedactor _redactor;
    private readonly TimeSpan _retention;
    private readonly object _ioGate = new();
    private long _failures;

    public JsonLinesTimelineStore(string directory, ITimelineRedactor redactor, TimeSpan retention)
    {
        _dir = directory ?? throw new ArgumentNullException(nameof(directory));
        _redactor = redactor ?? throw new ArgumentNullException(nameof(redactor));
        _retention = retention;
    }

    public long FailureCount => Interlocked.Read(ref _failures);

    public void Attach(ISessionTimeline timeline)
    {
        var path = Path.Combine(_dir, timeline.SessionId.ToString("N") + ".jsonl");
        timeline.Appended += e => Write(path, e);
    }

    private void Write(string path, SessionEvent e)
    {
        try
        {
            var r = _redactor.Redact(e);
            var line = JsonSerializer.Serialize(new
            {
                seq = r.Seq,
                utc = r.UtcTime,
                offsetMs = r.MonotonicOffset.TotalMilliseconds,
                source = r.Source.ToString(),
                kind = r.Kind.ToString(),
                severity = r.Severity.ToString(),
                sensitivity = r.Sensitivity.ToString(),
                message = r.Message,
                fields = r.Fields,
            });
            lock (_ioGate)
            {
                Directory.CreateDirectory(_dir);
                using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                using var w = new StreamWriter(fs);
                w.Write(line);
                w.Write('\n');
                w.Flush();
                fs.Flush(true);
            }
        }
        catch { Interlocked.Increment(ref _failures); }
    }

    private IEnumerable<string> SessionFiles()
    {
        if (!Directory.Exists(_dir)) yield break;
        foreach (var f in Directory.EnumerateFiles(_dir, "*.jsonl"))
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(f), "N", out _)) yield return f;
    }

    /// <summary>Deletes session files whose last write is older than the retention period.</summary>
    public void ApplyRetention()
    {
        try
        {
            var cutoff = DateTime.UtcNow - _retention;
            lock (_ioGate)
                foreach (var f in SessionFiles().ToList())
                {
                    try { if (File.GetLastWriteTimeUtc(f) < cutoff) File.Delete(f); }
                    catch { Interlocked.Increment(ref _failures); }
                }
        }
        catch { Interlocked.Increment(ref _failures); }
    }

    /// <summary>Deletes every session file in the directory (and nothing else).</summary>
    public void ClearAll()
    {
        try
        {
            lock (_ioGate)
                foreach (var f in SessionFiles().ToList())
                {
                    try { File.Delete(f); }
                    catch { Interlocked.Increment(ref _failures); }
                }
        }
        catch { Interlocked.Increment(ref _failures); }
    }
}
