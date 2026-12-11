namespace PixelWizard.Core.Media;

/// <summary>
/// One telemetry observation of the media link, taken about once a second while the transport is connected.
/// Unknown values are null (for example, no RTCP receiver report yet, or the media-jpeg path, which has no RTCP).
/// Callers must not feed samples while the transport is down: a down transport stops media entirely.
/// </summary>
/// <param name="At">Monotonic time of the sample (for example from a Stopwatch or TimeProvider).</param>
/// <param name="RttMs">Round-trip time in milliseconds, or null when unknown.</param>
/// <param name="LossFraction">Fraction of packets lost since the previous report, 0..1, or null when unknown.</param>
/// <param name="Backpressured">True when the send queue stayed above its high-water mark during the interval.</param>
public readonly record struct LinkSample(TimeSpan At, double? RttMs, double? LossFraction, bool Backpressured);

/// <summary>
/// One step of the quality ladder. Index 0 is the best quality. A rung with <see cref="Jpeg"/> set means
/// "stop the H.264 track and send media-jpeg StreamFrames instead" at <see cref="JpegQuality"/>.
/// </summary>
/// <param name="BitrateFactor">Multiplier on the pipeline's base H.264 bitrate (ignored on a JPEG rung).</param>
/// <param name="Fps">Target capture and encode rate.</param>
/// <param name="Scale">Resolution scale applied to the captured frame before encoding, 0 &lt; Scale ≤ 1.</param>
public sealed record QualityRung(int Index, string Name, double BitrateFactor, int Fps, double Scale, bool Jpeg = false, int JpegQuality = 0);

public enum LadderChange { None, Down, Up }

/// <summary>The result of one <see cref="QualityLadder.Observe"/>: the rung to use now and why it changed (if it did).</summary>
public sealed record QualityDecision(QualityRung Rung, LadderChange Change, string Reason);

/// <summary>Thresholds and timing for <see cref="QualityLadder"/>. The defaults suit a screen share over a relay.</summary>
public sealed record QualityLadderOptions
{
    /// <summary>A sample at or above this RTT is bad.</summary>
    public double BadRttMs { get; init; } = 400;
    /// <summary>A sample at or above this loss is bad.</summary>
    public double BadLoss { get; init; } = 0.05;
    /// <summary>A sample at or above this RTT steps down at once, without waiting for a second bad sample.</summary>
    public double SevereRttMs { get; init; } = 1000;
    /// <summary>A sample at or above this loss steps down at once.</summary>
    public double SevereLoss { get; init; } = 0.20;
    /// <summary>A sample counts as good only at or below this RTT (or when RTT is unknown).</summary>
    public double GoodRttMs { get; init; } = 200;
    /// <summary>A sample counts as good only at or below this loss (or when loss is unknown).</summary>
    public double GoodLoss { get; init; } = 0.01;
    /// <summary>Consecutive bad samples before one step down.</summary>
    public int BadSamplesToStepDown { get; init; } = 2;
    /// <summary>Continuous good time before one step up. Doubles after a flap, up to <see cref="MaxUpHold"/>.</summary>
    public TimeSpan UpHold { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>The longest the up-hold can grow to.</summary>
    public TimeSpan MaxUpHold { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>A step down within this time after a step up is a flap: the up-hold doubles.</summary>
    public TimeSpan FlapWindow { get; init; } = TimeSpan.FromSeconds(10);
}

/// <summary>
/// The adaptive quality state machine (Phase 7). Pure and deterministic: it sees only <see cref="LinkSample"/>s and
/// their timestamps, and decides which <see cref="QualityRung"/> the host pipeline should use. It never touches the
/// transport, the session or consent: adapting quality can lower or raise what is sent, never start or stop the
/// session, and it is only ever fed while media is already approved and flowing.
/// <code>
///   classify each sample:  Bad    = RTT ≥ BadRttMs or loss ≥ BadLoss or backpressured
///                          Severe = RTT ≥ SevereRttMs or loss ≥ SevereLoss
///                          Good   = not backpressured, RTT ≤ GoodRttMs (or unknown), loss ≤ GoodLoss (or unknown)
///                          otherwise Neutral (holds: resets the good streak, does not count toward a step down)
///   step down one rung:    after BadSamplesToStepDown consecutive Bad samples, or one Severe sample
///   step up one rung:      after UpHold of continuous Good samples
///   flap:                  a step down within FlapWindow of a step up doubles UpHold (capped at MaxUpHold);
///                          a full MaxUpHold with no step down restores the base UpHold
/// </code>
/// Steps are always one rung, so bitrate, rate and size change smoothly, and the last rung (media-jpeg in the default
/// ladder) is reached only by walking down every H.264 rung first. Not thread-safe: call from one thread.
/// </summary>
public sealed class QualityLadder
{
    /// <summary>
    /// The default ladder: four H.264 rungs, then media-jpeg. Pass <see cref="H264OnlyRungs"/> (or your own list)
    /// when there is no JPEG fallback, and <see cref="JpegOnlyRungs"/> when the session is on media-jpeg from the start.
    /// </summary>
    public static IReadOnlyList<QualityRung> DefaultRungs { get; } = new[]
    {
        new QualityRung(0, "h264-full", 1.00, 15, 1.00),
        new QualityRung(1, "h264-reduced", 0.70, 15, 1.00),
        new QualityRung(2, "h264-low", 0.50, 12, 0.75),
        new QualityRung(3, "h264-minimum", 0.30, 8, 0.50),
        new QualityRung(4, "jpeg-fallback", 0, 5, 0.50, Jpeg: true, JpegQuality: 50),
    };

    public static IReadOnlyList<QualityRung> H264OnlyRungs { get; } = DefaultRungs.Where(r => !r.Jpeg).ToArray();

    public static IReadOnlyList<QualityRung> JpegOnlyRungs { get; } = new[]
    {
        new QualityRung(0, "jpeg-full", 0, 10, 1.00, Jpeg: true, JpegQuality: 75),
        new QualityRung(1, "jpeg-reduced", 0, 8, 1.00, Jpeg: true, JpegQuality: 60),
        new QualityRung(2, "jpeg-low", 0, 5, 0.75, Jpeg: true, JpegQuality: 50),
        new QualityRung(3, "jpeg-minimum", 0, 3, 0.50, Jpeg: true, JpegQuality: 40),
    };

    private readonly IReadOnlyList<QualityRung> _rungs;
    private readonly QualityLadderOptions _o;
    private int _index;
    private int _badStreak;
    private TimeSpan? _goodSince;
    private TimeSpan? _lastUp;
    private TimeSpan _lastDown;
    private bool _anyDown;
    private TimeSpan _upHold;
    private TimeSpan? _lastAt;

    public QualityLadder(IReadOnlyList<QualityRung>? rungs = null, QualityLadderOptions? options = null)
    {
        _rungs = rungs ?? DefaultRungs;
        _o = options ?? new QualityLadderOptions();
        if (_rungs.Count == 0) throw new ArgumentException("A ladder needs at least one rung.", nameof(rungs));
        for (int i = 0; i < _rungs.Count; i++)
        {
            var r = _rungs[i];
            if (r.Index != i) throw new ArgumentException($"Rung {i} has index {r.Index}.", nameof(rungs));
            if (r.Fps <= 0 || r.Scale <= 0 || r.Scale > 1) throw new ArgumentException($"Rung {r.Name} is out of range.", nameof(rungs));
            if (!r.Jpeg && r.BitrateFactor <= 0) throw new ArgumentException($"Rung {r.Name} needs a bitrate factor.", nameof(rungs));
            if (r.Jpeg && (r.JpegQuality < 1 || r.JpegQuality > 100)) throw new ArgumentException($"Rung {r.Name} needs a JPEG quality.", nameof(rungs));
            // Once the ladder reaches media-jpeg it stays on JPEG rungs further down; it never goes back to H.264 below that.
            if (i > 0 && _rungs[i - 1].Jpeg && !r.Jpeg) throw new ArgumentException("H.264 rungs cannot follow a JPEG rung.", nameof(rungs));
        }
        if (_o.BadSamplesToStepDown < 1 || _o.UpHold <= TimeSpan.Zero || _o.MaxUpHold < _o.UpHold)
            throw new ArgumentException("Ladder options are out of range.", nameof(options));
        _upHold = _o.UpHold;
    }

    public IReadOnlyList<QualityRung> Rungs => _rungs;
    public QualityRung Current => _rungs[_index];
    /// <summary>The good time currently required before the next step up (grows after flaps).</summary>
    public TimeSpan CurrentUpHold => _upHold;

    /// <summary>Back to the best rung with no history. Call at the start of each session.</summary>
    public void Reset()
    {
        _index = 0;
        _badStreak = 0;
        _goodSince = null;
        _lastUp = null;
        _anyDown = false;
        _upHold = _o.UpHold;
        _lastAt = null;
    }

    public QualityDecision Observe(LinkSample s)
    {
        if (s.RttMs is < 0 || s.LossFraction is < 0 or > 1 || double.IsNaN(s.RttMs ?? 0) || double.IsNaN(s.LossFraction ?? 0))
            return Hold("ignored an invalid sample");
        // Out-of-order or repeated timestamps carry no new information.
        if (_lastAt is { } last && s.At <= last) return Hold("ignored a sample that is not newer than the last one");
        _lastAt = s.At;

        // A full MaxUpHold with no step down: the link has settled, so the up-hold returns to its base.
        if (_upHold > _o.UpHold && (!_anyDown || s.At - _lastDown >= _o.MaxUpHold)) _upHold = _o.UpHold;

        bool severe = s.RttMs >= _o.SevereRttMs || s.LossFraction >= _o.SevereLoss;
        bool bad = severe || s.Backpressured || s.RttMs >= _o.BadRttMs || s.LossFraction >= _o.BadLoss;
        bool good = !bad && (s.RttMs is null || s.RttMs <= _o.GoodRttMs) && (s.LossFraction is null || s.LossFraction <= _o.GoodLoss);

        if (bad)
        {
            _goodSince = null;
            _badStreak++;
            if (!severe && _badStreak < _o.BadSamplesToStepDown) return Hold("bad sample, waiting for another");
            _badStreak = 0;
            if (_index == _rungs.Count - 1) return Hold("bad link, already on the lowest rung");
            if (_lastUp is { } up && s.At - up < _o.FlapWindow) _upHold = TimeSpan.FromTicks(Math.Min(_upHold.Ticks * 2, _o.MaxUpHold.Ticks));
            _index++;
            _lastDown = s.At;
            _anyDown = true;
            return new QualityDecision(Current, LadderChange.Down, Describe(s, severe ? "severe" : "bad"));
        }

        _badStreak = 0;
        if (!good)
        {
            _goodSince = null;
            return Hold("neutral sample");
        }
        _goodSince ??= s.At;
        if (_index == 0) return Hold("good link, already on the best rung");
        if (s.At - _goodSince.Value < _upHold) return Hold("good link, waiting for the up-hold");
        _index--;
        _lastUp = s.At;
        _goodSince = s.At; // the next step up needs its own full hold
        return new QualityDecision(Current, LadderChange.Up, $"good link for {_upHold.TotalSeconds:0} s");
    }

    private QualityDecision Hold(string reason) => new(Current, LadderChange.None, reason);

    private static string Describe(LinkSample s, string what)
    {
        var parts = new List<string>();
        if (s.RttMs is { } rtt) parts.Add($"rtt {rtt:0} ms");
        if (s.LossFraction is { } loss) parts.Add($"loss {loss * 100:0.#}%");
        if (s.Backpressured) parts.Add("send queue backed up");
        return parts.Count == 0 ? $"{what} link" : $"{what} link: {string.Join(", ", parts)}";
    }
}
