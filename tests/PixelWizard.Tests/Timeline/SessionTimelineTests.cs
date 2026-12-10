using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PixelWizard.Core.Timeline;
using Xunit;

namespace PixelWizard.Tests.Timeline;

public class SessionTimelineTests
{
    private static SessionEvent Add(ISessionTimeline t, string msg = "m",
        SessionEventSensitivity s = SessionEventSensitivity.Public, IReadOnlyDictionary<string, string>? f = null) =>
        t.Append(SessionEventSource.System, SessionEventKind.Connected, SessionEventSeverity.Info, s, msg, f);

    [Fact]
    public void ConcurrentAppends_HaveContiguousSeq()
    {
        var t = new SessionTimeline(new TimelineOptions { MaxEventsInMemory = 20_000 });
        Parallel.For(0, 10_000, _ => Add(t));
        var snap = t.Snapshot();
        Assert.Equal(10_000, snap.Count);
        Assert.Equal(Enumerable.Range(1, 10_000).Select(i => (long)i), snap.Select(e => e.Seq));
        Assert.Equal(0, t.DroppedCount);
    }

    [Fact]
    public void Bounded_DropsOldestAndKeepsCounting()
    {
        var t = new SessionTimeline(new TimelineOptions { MaxEventsInMemory = 3 });
        for (int i = 0; i < 5; i++) Add(t);
        Assert.Equal(new long[] { 3, 4, 5 }, t.Snapshot().Select(e => e.Seq));
        Assert.Equal(2, t.DroppedCount);
    }

    [Fact]
    public void MaxEventsInMemory_MustBePositive() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new TimelineOptions { MaxEventsInMemory = 0 });

    [Fact]
    public void LongMessageAndFieldValues_AreTruncated()
    {
        var t = new SessionTimeline();
        var e = Add(t, new string('x', 100_000), f: new Dictionary<string, string> { ["k"] = new string('y', 100_000) });
        Assert.Equal(4096, e.Message.Length);
        Assert.Equal(4096, e.Fields["k"].Length);
    }

    [Fact]
    public void ThrowingSubscriber_DoesNotBreakAppendOrOthers()
    {
        var t = new SessionTimeline();
        int seen = 0;
        t.Appended += _ => throw new InvalidOperationException("boom");
        t.Appended += _ => seen++;
        var e = Add(t);
        Assert.Equal(1, e.Seq);
        Assert.Equal(1, seen);
        Assert.Single(t.Snapshot());
    }

    [Fact]
    public void UtcTime_ComesFromTimeProvider()
    {
        var fixedTime = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var t = new SessionTimeline(timeProvider: new FixedTime(fixedTime));
        Assert.Equal(fixedTime, Add(t).UtcTime);
    }

    [Theory]
    [InlineData(SessionEventSensitivity.Public)]
    [InlineData(SessionEventSensitivity.Personal)]
    [InlineData(SessionEventSensitivity.Secret)]
    public void SensitivityRedactor_OnlyBlanksSecret(SessionEventSensitivity s)
    {
        var t = new SessionTimeline();
        var e = Add(t, "hello", s, new Dictionary<string, string> { ["a"] = "v" });
        var r = new SensitivityRedactor().Redact(e);
        if (s == SessionEventSensitivity.Secret)
        {
            Assert.Equal("[redacted]", r.Message);
            Assert.Equal("[redacted]", r.Fields["a"]);
            Assert.Equal(e.Seq, r.Seq);
        }
        else
        {
            Assert.Equal(e, r);
        }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
