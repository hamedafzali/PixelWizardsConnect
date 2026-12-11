using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using PixelWizard.Signaling;
using Xunit;

namespace PixelWizard.Transport.WebRtc.Tests;

/// <summary>
/// The recovery state machine of <see cref="RecoverableWebRtcTransport"/> against an in-process scripted
/// WebSocket router: no ICE, no peer, no real network. Connection 1 is the original signaling socket (join,
/// then it answers <c>joined</c> with a rejoin token); later connections are rejoin attempts that the test scripts.
/// </summary>
public class RecoveryTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    private sealed class ScriptedRouter : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Func<int, WebSocket, Channel<string>, Task> _onRejoin;
        private readonly List<Task> _handlers = new();
        private readonly Task _accept;
        private int _connections;
        public int Port { get; }
        /// <summary>"connN:type" for every frame the router received.</summary>
        public Channel<string> Frames { get; } = Channel.CreateUnbounded<string>();

        public ScriptedRouter(Func<int, WebSocket, Channel<string>, Task> onRejoin)
        {
            _onRejoin = onRejoin;
            for (int attempt = 0; ; attempt++)
            {
                var probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                int port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                try { _listener.Prefixes.Add($"http://127.0.0.1:{port}/"); _listener.Start(); Port = port; break; }
                catch (HttpListenerException) when (attempt < 10) { _listener.Prefixes.Clear(); }
            }
            _accept = Task.Run(AcceptLoop);
        }

        private async Task AcceptLoop()
        {
            while (true)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync(); } catch { return; }
                int n = Interlocked.Increment(ref _connections);
                var ws = (await ctx.AcceptWebSocketAsync(null)).WebSocket;
                lock (_handlers) _handlers.Add(Task.Run(async () => { try { await Handle(n, ws); } catch { } }));
            }
        }

        private async Task Handle(int n, WebSocket ws)
        {
            if (n == 1)
            {
                await Receive(n, ws); // join
                await Send(ws, "{\"v\":1,\"type\":\"joined\",\"rejoinToken\":\"tok1\"}");
                while (await Receive(n, ws) != null) { }
                return;
            }
            await _onRejoin(n, ws, Frames);
        }

        public async Task<string?> Receive(int n, WebSocket ws)
        {
            var buf = new byte[8192];
            using var ms = new MemoryStream();
            while (true)
            {
                var r = await ws.ReceiveAsync(buf, CancellationToken.None);
                if (r.MessageType == WebSocketMessageType.Close) return null;
                ms.Write(buf, 0, r.Count);
                if (!r.EndOfMessage) continue;
                var type = (string)JsonNode.Parse(Encoding.UTF8.GetString(ms.ToArray()))!["type"]!;
                Frames.Writer.TryWrite($"conn{n}:{type}");
                return type;
            }
        }

        public static Task Send(WebSocket ws, string json) =>
            ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);

        public async Task WaitForFrame(string expected)
        {
            using var cts = new CancellationTokenSource(Limit);
            while (await Frames.Reader.WaitToReadAsync(cts.Token))
                while (Frames.Reader.TryRead(out var f))
                    if (f == expected) return;
            throw new TimeoutException($"router never saw {expected}");
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Abort();
            await _accept;
            Task[] hs; lock (_handlers) hs = _handlers.ToArray();
            try { await Task.WhenAll(hs).WaitAsync(Limit); } catch { }
        }
    }

    // Rejoin attempts: read the rejoin frame, then never answer (the network is still down) until the socket closes.
    private static readonly Func<int, WebSocket, Channel<string>, Task> Silent = async (n, ws, frames) =>
    {
        var buf = new byte[4096];
        while (true)
        {
            var r = await ws.ReceiveAsync(buf, CancellationToken.None);
            if (r.MessageType == WebSocketMessageType.Close) return;
            if (r.EndOfMessage) frames.Writer.TryWrite($"conn{n}:rejoin");
        }
    };

    private static readonly Func<int, WebSocket, Channel<string>, Task> Rejecting = async (n, ws, frames) =>
    {
        var buf = new byte[4096];
        await ws.ReceiveAsync(buf, CancellationToken.None);
        frames.Writer.TryWrite($"conn{n}:rejoin");
        await ScriptedRouter.Send(ws, "{\"v\":1,\"type\":\"error\",\"code\":\"rejoin-rejected\",\"message\":\"x\"}");
        try { await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "rejoin-rejected", CancellationToken.None); } catch { }
    };

    private sealed class Harness : IAsyncDisposable
    {
        public ScriptedRouter Router { get; }
        public RecoverableWebRtcTransport Transport { get; }
        public List<string> Events { get; } = new();
        public string? FailureMessage;
        public int Connects;
        private readonly TaskCompletionSource _disconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private Harness(ScriptedRouter router, RecoverableWebRtcTransport t) { Router = router; Transport = t; }

        public static async Task<Harness> StartAsync(Func<int, WebSocket, Channel<string>, Task> onRejoin, TimeSpan? window = null)
        {
            var router = new ScriptedRouter(onRejoin);
            var t = new RecoverableWebRtcTransport(() => new WebRtcTransport(), () => new SignalingClient("127.0.0.1", router.Port), WebRtcRole.Viewer)
            {
                Window = window ?? TimeSpan.FromSeconds(30), RetryDelay = TimeSpan.FromMilliseconds(50),
            };
            var h = new Harness(router, t);
            t.LinkLost += r => h.Events.Add("link-lost");
            t.RecoveryFailed += m => { h.FailureMessage = m; h.Events.Add("recovery-failed"); };
            t.Connected += () => { h.Connects++; h.Events.Add("connected"); };
            t.Disconnected += () => { h.Events.Add("disconnected"); h._disconnected.TrySetResult(); };
            var signaling = new SignalingClient("127.0.0.1", router.Port);
            await signaling.JoinAsync("AAAAAA").WaitAsync(Limit);
            await router.WaitForFrame("conn1:join");
            Assert.Equal("tok1", signaling.RejoinToken);
            t.MarkConnectedForTest(signaling);
            return h;
        }

        public Task Ended => _disconnected.Task.WaitAsync(Limit);
        public async ValueTask DisposeAsync() { Transport.Dispose(); await Router.DisposeAsync(); }
    }

    [Fact]
    public async Task LinkLoss_EntersRecovering_DropsSends_AndDoesNotRaiseConnected()
    {
        await using var h = await Harness.StartAsync(Silent);
        h.Transport.LoseLinkForTest();
        await h.Router.WaitForFrame("conn2:rejoin"); // the rejoin went to the router with the old token

        Assert.True(h.Transport.IsRecovering);
        Assert.False(h.Transport.IsConnected);
        await h.Transport.SendMessageAsync(new PixelWizard.Protocol.NetworkMessage { Type = PixelWizard.Protocol.MessageType.Ping, Data = new byte[1] });
        Assert.Equal(new[] { "link-lost" }, h.Events);
        Assert.Equal(0, h.Connects);
    }

    [Fact]
    public async Task StopDuringRecovery_EndsAtOnce_SendsBye_AndReportsNoFailure()
    {
        await using var h = await Harness.StartAsync(Silent);
        h.Transport.LoseLinkForTest();
        await h.Router.WaitForFrame("conn2:rejoin");

        h.Transport.Disconnect();
        await h.Ended;
        await h.Router.WaitForFrame("conn1:bye"); // the router can end the room

        Assert.False(h.Transport.IsRecovering);
        Assert.Equal(new[] { "link-lost", "disconnected" }, h.Events);
        Assert.Null(h.FailureMessage);
    }

    [Fact]
    public async Task WindowExpiry_EndsWithPlainMessage_ThenDisconnected()
    {
        await using var h = await Harness.StartAsync(Silent, window: TimeSpan.FromMilliseconds(600));
        h.Transport.LoseLinkForTest();
        await h.Ended;

        Assert.Equal(new[] { "link-lost", "recovery-failed", "disconnected" }, h.Events);
        Assert.Equal(RecoverableWebRtcTransport.RecoveryFailedMessage, h.FailureMessage);
        Assert.Contains("new code", h.FailureMessage);
        Assert.False(h.Transport.IsRecovering);
        Assert.Equal(0, h.Connects);
    }

    [Fact]
    public async Task RejoinRejected_EndsAtOnce_WithoutWaitingForTheWindow()
    {
        await using var h = await Harness.StartAsync(Rejecting);
        h.Transport.LoseLinkForTest();
        await h.Ended; // far inside the 30 s window

        Assert.Equal(new[] { "link-lost", "recovery-failed", "disconnected" }, h.Events);
        Assert.Equal(RecoverableWebRtcTransport.RecoveryFailedMessage, h.FailureMessage);
    }

    [Fact]
    public void RecoveryWindow_MatchesTheRouterRejoinWindow() =>
        Assert.Equal(TimeSpan.FromSeconds(30), RecoverableWebRtcTransport.RecoveryWindow);
}
