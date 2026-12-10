using System;
using System.IO;
using System.Linq;
using PixelWizard.Core.Timeline;
using Xunit;

namespace PixelWizard.Tests.Timeline;

public class JsonLinesTimelineStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pwtl-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void WritesRedactedLines_SecretNeverOnDisk()
    {
        var t = new SessionTimeline();
        var store = new JsonLinesTimelineStore(_dir, new SensitivityRedactor(), TimeSpan.FromDays(1));
        store.Attach(t);
        t.Append(SessionEventSource.Host, SessionEventKind.Connected, SessionEventSeverity.Info,
            SessionEventSensitivity.Public, "hello");
        t.Append(SessionEventSource.Host, SessionEventKind.HandshakeVerified, SessionEventSeverity.Info,
            SessionEventSensitivity.Secret, "TOPSECRET-msg",
            new System.Collections.Generic.Dictionary<string, string> { ["tok"] = "TOPSECRET-field" });

        var file = Path.Combine(_dir, t.SessionId.ToString("N") + ".jsonl");
        var text = File.ReadAllText(file);
        Assert.Equal(2, File.ReadAllLines(file).Length);
        Assert.Contains("hello", text);
        Assert.DoesNotContain("TOPSECRET", text);
        Assert.Contains("[redacted]", text);
        Assert.Equal(0, store.FailureCount);
    }

    [Fact]
    public void IoFailure_IsSwallowedAndCounted()
    {
        Directory.CreateDirectory(_dir);
        var blocker = Path.Combine(_dir, "file");
        File.WriteAllText(blocker, "x");
        var t = new SessionTimeline();
        var store = new JsonLinesTimelineStore(Path.Combine(blocker, "sub"), new SensitivityRedactor(), TimeSpan.FromDays(1));
        store.Attach(t);
        var e = t.Append(SessionEventSource.Host, SessionEventKind.Connected, SessionEventSeverity.Info,
            SessionEventSensitivity.Public, "x");
        Assert.Equal(1, e.Seq);
        Assert.Equal(1, store.FailureCount);
    }

    [Fact]
    public void ApplyRetention_DeletesOnlyOldGuidNamedJsonl()
    {
        Directory.CreateDirectory(_dir);
        var oldGuid = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".jsonl");
        var newGuid = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".jsonl");
        var oldOther = Path.Combine(_dir, "notes.jsonl");
        var oldTxt = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".txt");
        foreach (var f in new[] { oldGuid, newGuid, oldOther, oldTxt }) File.WriteAllText(f, "x");
        var past = DateTime.UtcNow.AddDays(-30);
        foreach (var f in new[] { oldGuid, oldOther, oldTxt }) File.SetLastWriteTimeUtc(f, past);

        new JsonLinesTimelineStore(_dir, new SensitivityRedactor(), TimeSpan.FromDays(7)).ApplyRetention();

        Assert.False(File.Exists(oldGuid));
        Assert.True(File.Exists(newGuid));
        Assert.True(File.Exists(oldOther));
        Assert.True(File.Exists(oldTxt));
    }

    [Fact]
    public void ClearAll_DeletesOnlySessionFiles()
    {
        Directory.CreateDirectory(_dir);
        var a = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".jsonl");
        var other = Path.Combine(_dir, "keep.jsonl");
        File.WriteAllText(a, "x");
        File.WriteAllText(other, "x");
        new JsonLinesTimelineStore(_dir, new SensitivityRedactor(), TimeSpan.FromDays(7)).ClearAll();
        Assert.False(File.Exists(a));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void RetentionAndClear_OnMissingDirectory_DoNotThrow()
    {
        var s = new JsonLinesTimelineStore(_dir, new SensitivityRedactor(), TimeSpan.Zero);
        s.ApplyRetention();
        s.ClearAll();
        Assert.Empty(Directory.Exists(_dir) ? Directory.GetFiles(_dir) : Array.Empty<string>());
    }
}
