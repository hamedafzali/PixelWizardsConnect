using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using PixelWizard.Transport.Tcp;
using Xunit;

namespace PixelWizard.Tests
{
    /// <summary>
    /// A TLS viewer against a host that accepts but never answers the ClientHello (a host
    /// listening in plaintext does exactly this) used to hang in ConnectAsync forever.
    /// </summary>
    public class TcpTransportHandshakeTimeoutTests : IDisposable
    {
        private readonly string _pinStorePath =
            Path.Combine(Path.GetTempPath(), $"pixelwizard-pins-{Guid.NewGuid():N}.json");

        public void Dispose()
        {
            if (File.Exists(_pinStorePath)) File.Delete(_pinStorePath);
        }

        [Fact]
        public async Task SilentHost_ConnectTimesOut_WithErrorThenDisconnected()
        {
            var silent = new TcpListener(IPAddress.Loopback, 0);
            silent.Start();
            int port = ((IPEndPoint)silent.LocalEndpoint).Port;
            var accepting = silent.AcceptTcpClientAsync();
            try
            {
                var client = new TcpTransport(new CertificatePinStore(_pinStorePath))
                {
                    HandshakeTimeout = TimeSpan.FromMilliseconds(300)
                };
                Exception? error = null;
                bool disconnectedAfterError = false;
                client.Error += ex => error = ex;
                client.Disconnected += () => disconnectedAfterError = error != null;

                var sw = Stopwatch.StartNew();
                var connecting = client.ConnectAsync("127.0.0.1", port, useTls: true);
                var finished = await Task.WhenAny(connecting, Task.Delay(TimeSpan.FromSeconds(10)));

                Assert.Same(connecting, finished);
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
                Assert.IsType<TlsHandshakeTimeoutException>(error);
                Assert.True(disconnectedAfterError);
                Assert.False(client.IsConnected);
            }
            finally
            {
                silent.Stop();
                try { (await accepting).Dispose(); } catch { }
            }
        }

        private static int GetFreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        private static async Task<TcpClient> ConnectRawWithRetryAsync(int port)
        {
            // The server binds asynchronously after StartServerAsync is called.
            for (int i = 0; i < 100; i++)
            {
                var raw = new TcpClient();
                try { await raw.ConnectAsync(IPAddress.Loopback, port); return raw; }
                catch (SocketException) { raw.Dispose(); await Task.Delay(20); }
            }
            throw new TimeoutException("server never started listening");
        }

        [Fact]
        public async Task SilentClient_ServerHandshakeTimesOut_WithErrorThenDisconnected()
        {
            int port = GetFreePort();
            using var server = new TcpTransport(new CertificatePinStore(_pinStorePath))
            {
                HandshakeTimeout = TimeSpan.FromMilliseconds(300)
            };
            Exception? error = null;
            bool disconnectedAfterError = false;
            var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            server.Error += ex => error = ex;
            server.Disconnected += () => { disconnectedAfterError = error != null; disconnected.TrySetResult(); };

            var serving = server.StartServerAsync(port, useTls: true);
            using var raw = await ConnectRawWithRetryAsync(port); // connects, never speaks TLS

            var sw = Stopwatch.StartNew();
            var finished = await Task.WhenAny(disconnected.Task, Task.Delay(TimeSpan.FromSeconds(10)));

            Assert.Same(disconnected.Task, finished);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
            await serving;
            Assert.IsType<TlsHandshakeTimeoutException>(error);
            Assert.DoesNotContain("without TLS", error!.Message);
            Assert.True(disconnectedAfterError);
            Assert.False(server.IsConnected);
        }

        [Fact]
        public async Task NormalTlsClient_StillConnects_UnderServerHandshakeTimeout()
        {
            int port = GetFreePort();
            using var server = new TcpTransport(new CertificatePinStore(_pinStorePath))
            {
                HandshakeTimeout = TimeSpan.FromSeconds(5)
            };
            var serverConnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            server.Connected += () => serverConnected.TrySetResult();
            Exception? serverError = null;
            server.Error += ex => serverError = ex;
            var serving = server.StartServerAsync(port, useTls: true);

            var client = new TcpTransport(new CertificatePinStore(_pinStorePath));
            // Retry until the listener is bound.
            for (int i = 0; i < 100 && !client.IsConnected && !serverConnected.Task.IsCompleted; i++)
            {
                await client.ConnectAsync("127.0.0.1", port, useTls: true);
                if (!client.IsConnected) { client = new TcpTransport(new CertificatePinStore(_pinStorePath)); await Task.Delay(20); }
            }

            var finished = await Task.WhenAny(serverConnected.Task, Task.Delay(TimeSpan.FromSeconds(10)));
            Assert.Same(serverConnected.Task, finished);
            Assert.Null(serverError);
            Assert.True(server.IsConnected);
            client.Disconnect();
            await serving;
        }
    }
}
