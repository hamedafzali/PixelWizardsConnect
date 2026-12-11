using PixelWizard.Core;
using PixelWizard.Core.Interfaces;
using PixelWizard.Core.Media;
using PixelWizard.Media.H264;
using Xunit;

namespace PixelWizard.FFmpeg.Tests;

/// <summary>P7.1: H264HostPipeline.Apply against the vendored FFmpeg (skipped without PIXELWIZARD_FFMPEG_DIR).</summary>
public sealed class H264PipelineApplyTests
{
    private sealed class Track : IVideoTrackTransport
    {
        public readonly List<(int Bytes, bool Idr)> Units = new();
        public bool VideoTrackNegotiated => true;
        public void SendVideoAccessUnit(byte[] annexB, uint durationRtpUnits)
        {
            lock (Units) Units.Add((annexB.Length, AnnexB.NalTypes(annexB).Contains(5)));
        }
        public event Action<byte[], uint>? VideoAccessUnitReceived { add { } remove { } }
        public void RequestKeyframe() { }
        public event Action? KeyframeRequested { add { } remove { } }
        public int IdrCount { get { lock (Units) return Units.Count(u => u.Idr); } }
    }

    private sealed class Capture : IRawScreenCapture
    {
        public string DisplayId => "test";
        public RawFrame? CaptureRaw()
        {
            var f = RawFrame.Rent(640, 480, "test");
            var p = f.Pixels;
            for (int i = 0; i < p.Length; i++) p[i] = (byte)(i * 7);
            return f;
        }
        public void Dispose() { }
    }

    [FactIfFfmpeg]
    public void Apply_ReopensTheEncoderAtTheRungSizeWithAnIdr()
    {
        Assert.True(FfmpegLoader.TryLoad(Environment.GetEnvironmentVariable(FactIfFfmpegAttribute.EnvVar)!, out var err), err);
        var track = new Track();
        using var pipeline = new H264HostPipeline(track, new Capture(), fps: 30);
        Assert.True(pipeline.TryStart(out var reason), reason);
        SpinWait.SpinUntil(() => pipeline.AccessUnitsSent >= 3, TimeSpan.FromSeconds(10));
        int idrBefore = track.IdrCount;

        pipeline.Apply(QualityLadder.DefaultRungs[3]); // 50 % scale, 8 fps, 30 % bitrate
        Assert.True(SpinWait.SpinUntil(() => pipeline.EncoderReopens >= 1 && track.IdrCount > idrBefore, TimeSpan.FromSeconds(10)));
        Assert.True(pipeline.IsRunning);
    }
}
