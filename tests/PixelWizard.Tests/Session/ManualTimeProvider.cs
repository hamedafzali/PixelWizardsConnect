using System;
using System.Collections.Generic;
using System.Threading;

namespace PixelWizard.Tests.Session;

/// <summary>A hand-driven <see cref="TimeProvider"/>: timers fire only when the test advances time or fires them directly.</summary>
public sealed class ManualTimeProvider : TimeProvider
{
    private readonly List<ManualTimer> _timers = new();
    private TimeSpan _now = TimeSpan.Zero;

    public int LiveTimerCount => _timers.FindAll(t => !t.Disposed).Count;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var t = new ManualTimer(callback, state, _now + dueTime, period);
        _timers.Add(t);
        return t;
    }

    /// <summary>Moves time forward, firing each live timer at every period boundary it crosses.</summary>
    public void Advance(TimeSpan by)
    {
        var target = _now + by;
        while (true)
        {
            ManualTimer? next = null;
            foreach (var t in _timers.ToArray())
                if (!t.Disposed && t.Period > TimeSpan.Zero && t.Next <= target && (next == null || t.Next < next.Next)) next = t;
            if (next == null) break;
            _now = next.Next;
            next.Next += next.Period;
            next.Callback(next.State);
        }
        _now = target;
    }

    /// <summary>Simulates a tick that was already queued when its timer was disposed: runs every callback, disposed or not.</summary>
    public void FireEvenIfDisposed()
    {
        foreach (var t in _timers.ToArray()) t.Callback(t.State);
    }

    private sealed class ManualTimer : ITimer
    {
        public ManualTimer(TimerCallback cb, object? state, TimeSpan next, TimeSpan period)
        { Callback = cb; State = state; Next = next; Period = period; }
        public TimerCallback Callback { get; }
        public object? State { get; }
        public TimeSpan Next { get; set; }
        public TimeSpan Period { get; }
        public bool Disposed { get; private set; }
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;
        public void Dispose() => Disposed = true;
        public System.Threading.Tasks.ValueTask DisposeAsync() { Disposed = true; return default; }
    }
}
