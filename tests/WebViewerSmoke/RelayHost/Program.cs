// Test-only host for the Pro Workbench relay smoke (see ../drive-relay.mjs).
//
// Registers with a real router over /signal, prints "CODE <code>", waits for the browser viewer to
// join, establishes the WebRTC transport as the offerer, runs HostSession (Hello, Handshake with an
// empty secret) and then APPROVES AUTOMATICALLY. The auto-approve exists in this test host only; the
// real hosts always ask the person first (ConsentGate). It then sends a small JPEG frame repeatedly
// so the browser has something to draw whenever its media-jpeg channel opens.
using PixelWizard.Protocol;
using PixelWizard.Session;
using PixelWizard.Signaling;
using PixelWizard.Transport.WebRtc;
using SkiaSharp;

if (args.Length < 1 || !int.TryParse(args[0], out int routerPort))
{
    Console.WriteLine("ERROR usage: RelayHost <routerPort>");
    return 2;
}

var hello = new HelloMessage
{
    ProtocolVersion = ProtocolVersions.Current,
    Role = PeerRole.Full,
    Codecs = SupportedCodecs.Jpeg,
    MaxConcurrentStreams = 1,
};

using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
var ct = cts.Token;
using var transport = new WebRtcTransport { EstablishTimeout = TimeSpan.FromSeconds(30) };
using var session = new HostSession(transport, hello, "");
session.HandshakeVerified += () =>
{
    Console.WriteLine("HANDSHAKE verified, approving (test host only)");
    session.Approve();
};
session.Approved += () => Console.WriteLine("APPROVED");
session.Disconnected += () => Console.WriteLine("DISCONNECTED");

await using var sig = new SignalingClient("http://127.0.0.1", routerPort);
var reg = await sig.RegisterAsync(ct);
Console.WriteLine($"CODE {reg.Code}");
Console.Out.Flush();
var peer = await sig.WaitForPeerAsync(ct);
await transport.EstablishAsync(sig, peer.Turn, WebRtcRole.Host, ct: ct);
Console.WriteLine("ESTABLISHED");
Console.Out.Flush();

var jpeg = MakeJpeg(64, 48);
var frame = new ScreenDelta { X = 0, Y = 0, Width = 64, Height = 48, ImageData = jpeg };
bool full = true;
var until = DateTime.UtcNow.AddSeconds(60);
while (DateTime.UtcNow < until && !ct.IsCancellationRequested)
{
    if (session.IsApproved)
    {
        await session.SendFrameAsync(frame, full);
        full = false;
    }
    await Task.Delay(300, ct).ContinueWith(_ => { });
}
return 0;

static byte[] MakeJpeg(int w, int h)
{
    using var bitmap = new SKBitmap(w, h);
    using (var canvas = new SKCanvas(bitmap))
    {
        canvas.Clear(new SKColor(30, 120, 220));
        using var paint = new SKPaint { Color = new SKColor(250, 200, 40) };
        canvas.DrawRect(8, 8, w / 2f, h / 2f, paint);
    }
    using var image = SKImage.FromBitmap(bitmap);
    using var data = image.Encode(SKEncodedImageFormat.Jpeg, 90);
    return data.ToArray();
}
