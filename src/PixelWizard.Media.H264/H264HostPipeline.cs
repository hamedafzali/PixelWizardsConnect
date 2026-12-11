using System.Diagnostics;
using PixelWizard.Core;
using PixelWizard.Core.Interfaces;
using PixelWizard.Core.Media;

namespace PixelWizard.Media.H264;

/// <summary>
/// Capture, encode, send: grabs raw frames at a target rate, encodes them with <see cref="H264Encoder"/> and
/// writes each access unit to the video track. Built and started only after the host approved the viewer
/// (<c>HostSession.Approve</c>, PHASE4-PLAN D4); nothing here exists before that.
/// The first frame is a keyframe, a periodic IDR comes from the encoder's GOP, and a viewer PLI
/// (<see cref="IVideoTrackTransport.KeyframeRequested"/>) forces one. The encoder has pipeline latency
/// (VideoToolbox about 3 frames, h264_mf more), so the next output after a request is not the IDR; the
/// requester just waits. A change of capture size re-creates the encoder at the new size, again opening with
/// an IDR. The capture is not owned: the caller disposes it.
/// <see cref="Apply"/> (P7.1) hands a <see cref="QualityRung"/> to the pipeline thread, which then changes the
/// frame rate, scales each captured frame and re-opens the encoder at the rung's size and bitrate (again with an
/// IDR) before its next frame. The encoder is only ever touched by that one thread.
/// </summary>
public sealed class H264HostPipeline : IHostVideoPipeline, IQualityAdaptable
{
    public const int DefaultFps = 15;
    private readonly IVideoTrackTransport _track;
    private readonly IRawScreenCapture _capture;
    private readonly int _fps;
    private readonly int _gopSeconds;
    private readonly Action<string>? _log;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _cts = new();
    private H264Encoder? _encoder;
    private Thread? _thread;
    private volatile bool _keyframeRequested;
    private bool _started;
    private bool _stopped;
    private volatile bool _runEnded;
    private long _framesEncoded, _accessUnitsSent, _keyframesSent, _reopens;
    // The newest rung from Apply (any thread); the pipeline thread takes it before its next frame.
    private volatile QualityRung? _pendingRung;
    private QualityRung? _activeRung;
    private EncodePlan _openPlan;

    public H264HostPipeline(IVideoTrackTransport track, IRawScreenCapture capture, int fps = DefaultFps, int gopSeconds = 2, Action<string>? log = null)
    {
        _track = track ?? throw new ArgumentNullException(nameof(track));
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _fps = fps; _gopSeconds = gopSeconds; _log = log;
    }

    public string? EncoderName => _encoder?.EncoderName;
    public long FramesEncoded => Interlocked.Read(ref _framesEncoded);
    public long AccessUnitsSent => Interlocked.Read(ref _accessUnitsSent);
    /// <summary>Access units that contained an IDR slice.</summary>
    public long KeyframesSent => Interlocked.Read(ref _keyframesSent);
    /// <summary>How many times the encoder was re-created after the first open (size, rate or bitrate changed).</summary>
    public long EncoderReopens => Interlocked.Read(ref _reopens);

    public bool IsRunning { get { lock (_gate) return _started && !_stopped && !_runEnded; } }

    /// <inheritdoc />
    public void Apply(QualityRung rung) => _pendingRung = rung ?? throw new ArgumentNullException(nameof(rung));

    public bool TryStart(out string reason)
    {
        lock (_gate)
        {
            if (_started || _stopped) { reason = "already started or stopped"; return false; }
            if (!FfmpegLoader.IsLoaded) { reason = "FFmpeg is not loaded"; return false; }
            RawFrame? first = null;
            try
            {
                first = _capture.CaptureRaw();
                if (first == null) { reason = "screen capture returned no frame"; return false; }
                _activeRung = _pendingRung;
                var plan = EncodePlan.For(first.Width, first.Height, _fps, _activeRung is { Jpeg: false } r ? r : null);
                if (!OpenEncoder(plan, out reason)) return false;
                _track.KeyframeRequested += OnKeyframeRequested;
                _started = true;
                var firstFrame = first; first = null;
                _thread = new Thread(() => Run(firstFrame)) { IsBackground = true, Name = "h264-host-pipeline" };
                _thread.Start();
                return true;
            }
            catch (Exception ex) { reason = ex.Message; return false; }
            finally { first?.Dispose(); }
        }
    }

    private bool OpenEncoder(EncodePlan plan, out string reason)
    {
        bool reopen = _encoder != null;
        _encoder?.Dispose();
        _encoder = null;
        if (!H264Encoder.TryCreate(plan.Width, plan.Height, plan.Fps, plan.Bitrate, out var enc, out reason, gopSize: plan.Fps * _gopSeconds)) return false;
        _encoder = enc;
        _openPlan = plan;
        if (reopen) Interlocked.Increment(ref _reopens);
        _log?.Invoke($"H.264 host encoder {enc!.EncoderName} {plan.Width}x{plan.Height}@{plan.Fps} {plan.Bitrate / 1000} kbps");
        return true;
    }

    private void OnKeyframeRequested() => _keyframeRequested = true;

    private void Run(RawFrame? first)
    {
        var token = _cts.Token;
        var clock = Stopwatch.StartNew();
        long frameTicks = Stopwatch.Frequency / _openPlan.Fps;
        long next = 0;
        long lastSend = 0;
        bool sentAny = false;
        try
        {
            while (!token.IsCancellationRequested)
            {
                long wait = next - clock.ElapsedTicks;
                if (wait > 0) { if (token.WaitHandle.WaitOne(TimeSpan.FromSeconds((double)wait / Stopwatch.Frequency))) break; }
                next = Math.Max(next + frameTicks, clock.ElapsedTicks); // a slow capture skips ahead instead of bursting

                // A rung from Apply is taken here, on the thread that owns the encoder.
                var pending = _pendingRung;
                if (!ReferenceEquals(pending, _activeRung))
                {
                    _activeRung = pending;
                    if (pending is { Jpeg: false }) frameTicks = Stopwatch.Frequency / Math.Max(1, pending.Fps);
                }

                var captured = first ?? _capture.CaptureRaw();
                first = null;
                if (captured == null) continue;
                using (captured)
                {
                    var rung = _activeRung is { Jpeg: false } r ? r : null;
                    var frame = rung == null ? captured : FrameScaler.Scale(captured, rung.Scale);
                    try
                    {
                        var plan = EncodePlan.For(captured.Width, captured.Height, _fps, rung);
                        // Size, rate or bitrate changed: a new encoder, which opens with an IDR.
                        if (plan != _openPlan && !OpenEncoder(plan, out var why)) { _log?.Invoke("H.264 re-open failed: " + why); break; }
                        EncodeAndSend(frame, clock, frameTicks, token, ref sentAny, ref lastSend);
                    }
                    finally { if (!ReferenceEquals(frame, captured)) frame.Dispose(); }
                }
            }
        }
        catch (Exception ex) { if (!token.IsCancellationRequested) _log?.Invoke("H.264 host pipeline stopped: " + ex.Message); }
        finally
        {
            _runEnded = true;
            first?.Dispose();
            // The encoder is only ever touched by this thread once it runs, so it is released here.
            lock (_gate) { _encoder?.Dispose(); _encoder = null; }
        }
    }

    private void EncodeAndSend(RawFrame frame, Stopwatch clock, long frameTicks, CancellationToken token, ref bool sentAny, ref long lastSend)
    {
        if (_keyframeRequested) { _keyframeRequested = false; _encoder!.RequestKeyframe(); }
        var units = _encoder!.Encode(frame);
        Interlocked.Increment(ref _framesEncoded);
        foreach (var au in units)
        {
            long now = clock.ElapsedTicks;
            long dur = sentAny ? now - lastSend : frameTicks;
            lastSend = now; sentAny = true;
            if (token.IsCancellationRequested) break;
            _track.SendVideoAccessUnit(au.AnnexB, (uint)Math.Max(1, dur * 90000 / Stopwatch.Frequency));
            Interlocked.Increment(ref _accessUnitsSent);
            if (AnnexB.NalTypes(au.AnnexB).Contains(5)) Interlocked.Increment(ref _keyframesSent);
        }
    }

    public void Stop()
    {
        Thread? t;
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
            _track.KeyframeRequested -= OnKeyframeRequested;
            try { _cts.Cancel(); } catch { }
            t = _thread;
        }
        if (t != null) { if (t != Thread.CurrentThread) t.Join(TimeSpan.FromSeconds(3)); }
        else lock (_gate) { _encoder?.Dispose(); _encoder = null; } // never started
    }

    public void Dispose()
    {
        Stop();
        _cts.Dispose();
    }
}
