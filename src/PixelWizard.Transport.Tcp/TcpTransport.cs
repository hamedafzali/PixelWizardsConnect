using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using PixelWizard.Core.Interfaces;
using PixelWizard.Protocol;

namespace PixelWizard.Transport.Tcp
{
    public class TcpTransport : ITcpSessionTransport
    {
        private TcpClient? _tcpClient;
        private Stream? _stream;
        private CancellationTokenSource? _cts;
        // The listener of a StartServerAsync still waiting to accept. Whoever takes it first
        // (Interlocked.Exchange) owns the outcome: StartServerAsync after a successful accept,
        // or Disconnect cancelling the pending accept -- so a stop racing an accept can never
        // leave a live connection behind.
        private TcpListener? _pendingListener;
        private bool _isConnected;
        private readonly CertificatePinStore _pinStore;
        // Messages are sent from several threads at once (frames, pings and pongs, input,
        // chat). One message's writes must not interleave with another's, and an SslStream
        // throws on a write while another is pending.
        private readonly SemaphoreSlim _sendLock = new(1, 1);

        internal static readonly CertificatePinStore SharedPinStore = new();

        public TcpTransport() : this(SharedPinStore) { }

        internal TcpTransport(CertificatePinStore pinStore)
        {
            _pinStore = pinStore;
        }

        /// <summary>
        /// Forgets a previously pinned certificate fingerprint for host:port, so the next
        /// connection re-pins instead of refusing. Needed because legitimate hosts reinstall
        /// and regenerate certificates — without this the product bricks itself against them.
        /// </summary>
        public static bool ForgetPin(string host, int port) => SharedPinStore.Forget($"{host}:{port}");

        /// <summary>
        /// Replaces the pin for host:port with <paramref name="newFingerprint"/>, but only if the
        /// stored pin still equals <paramref name="expectedOldFingerprint"/>. Returns false (and
        /// changes nothing) otherwise. Lets "trust the new certificate" pin exactly the
        /// fingerprint the user was shown, rather than whatever arrives on the next connect.
        /// </summary>
        public static bool ReplacePin(string host, int port, string expectedOldFingerprint, string newFingerprint) =>
            SharedPinStore.ReplacePin($"{host}:{port}", expectedOldFingerprint, newFingerprint);

        public event Action<NetworkMessage>? MessageReceived;
        public event Action? Connected;
        public event Action? Disconnected;
        public event Action<Exception>? Error;
        public event Action<Exception>? HandlerError;
        public event Action<int>? BytesReceived;
        public event Action<int>? BytesSent;

        /// <summary>
        /// A frame with valid framing and length arrived with a <see cref="MessageType"/> byte
        /// this build doesn't recognize (e.g. a newer peer). The payload is discarded and the
        /// session continues — this is the mechanism that lets peers upgrade independently
        /// instead of every version needing to match exactly.
        /// </summary>
        public event Action<byte>? UnknownMessageTypeSkipped;

        /// <summary>
        /// A handler is considered stuck, not just unlucky, once it has failed on this many
        /// consecutive messages -- see <see cref="RepeatedHandlerFailureException"/>.
        /// </summary>
        internal const int MaxConsecutiveHandlerFailures = 5;

        /// <summary>
        /// How long <see cref="ConnectAsync"/> waits for the host to complete the TLS handshake
        /// (a host listening in plaintext never answers, which used to hang the viewer forever),
        /// and how long <see cref="StartServerAsync"/> waits for a connecting peer to complete it.
        /// </summary>
        internal TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(10);

        public bool IsConnected => _isConnected && _tcpClient?.Connected == true;

        public async Task ConnectAsync(string host, int port, bool useTls = true)
        {
            try
            {
                _tcpClient = new TcpClient();
                await _tcpClient.ConnectAsync(host, port);
                Stream stream = _tcpClient.GetStream();

                if (useTls)
                {
                    string pinKey = $"{host}:{port}";
                    Exception? pinningFailure = null;

                    var ssl = new SslStream(stream, false,
                        (sender, cert, chain, errors) => ValidatePin(pinKey, cert, out pinningFailure));

                    using var handshakeCts = new CancellationTokenSource(HandshakeTimeout);
                    try
                    {
                        await ssl.AuthenticateAsClientAsync(
                            new SslClientAuthenticationOptions { TargetHost = host }, handshakeCts.Token);
                    }
                    catch when (pinningFailure != null)
                    {
                        throw pinningFailure;
                    }
                    catch (OperationCanceledException) when (handshakeCts.IsCancellationRequested)
                    {
                        throw new TlsHandshakeTimeoutException(
                            $"'{pinKey}' accepted the connection but did not complete the TLS handshake " +
                            $"within {HandshakeTimeout.TotalSeconds:0.#} s; it may be listening without TLS.");
                    }

                    stream = ssl;
                }

                Activate(stream);
            }
            catch (Exception ex)
            {
                Error?.Invoke(ex);
                Disconnect();
            }
        }

        public async Task StartServerAsync(int port, bool useTls = true)
        {
            // Outside the try: a port that can't be bound faults the returned task before
            // anything is awaited, instead of looking like a session that connected and dropped.
            var listener = new TcpListener(IPAddress.Any, port);
            try { listener.Start(); }
            catch { listener.Stop(); throw; }
            try
            {
                _pendingListener = listener;
                TcpClient accepted;
                try
                {
                    accepted = await listener.AcceptTcpClientAsync();
                }
                catch (Exception) when (Volatile.Read(ref _pendingListener) != listener)
                {
                    // Disconnect() stopped the pending accept: a deliberate stop, not an
                    // error, and Disconnect has already raised Disconnected.
                    return;
                }
                if (Interlocked.Exchange(ref _pendingListener, null) != listener)
                {
                    // Disconnect() won the race after the accept completed -- drop the client.
                    accepted.Dispose();
                    return;
                }
                listener.Stop();
                _tcpClient = accepted;

                Stream stream = _tcpClient.GetStream();

                if (useTls)
                {
                    var cert = GetOrCreateSelfSignedCert();
                    var ssl = new SslStream(stream, false);
                    using var handshakeCts = new CancellationTokenSource(HandshakeTimeout);
                    try
                    {
                        await ssl.AuthenticateAsServerAsync(
                            new SslServerAuthenticationOptions
                            {
                                ServerCertificate = cert,
                                ClientCertificateRequired = false
                            }, handshakeCts.Token);
                    }
                    catch (OperationCanceledException) when (handshakeCts.IsCancellationRequested)
                    {
                        // A peer that connects and never speaks TLS must not hold the host forever.
                        // Release the stalled socket; the catch below raises Error and Disconnects.
                        ssl.Dispose();
                        throw new TlsHandshakeTimeoutException(
                            $"The connecting peer did not complete the TLS handshake " +
                            $"within {HandshakeTimeout.TotalSeconds:0.#} s.");
                    }
                    stream = ssl;
                }

                Activate(stream);
            }
            catch (Exception ex)
            {
                Error?.Invoke(ex);
                Disconnect();
            }
        }

        public async Task SendMessageAsync(NetworkMessage message)
        {
            if (!IsConnected || _stream == null)
                return;

            await _sendLock.WaitAsync();
            try
            {
                if (!IsConnected) return;
                byte[] data = message.Serialize();
                byte[] len = BitConverter.GetBytes(data.Length);
                await _stream.WriteAsync(len, 0, 4);
                await _stream.WriteAsync(data, 0, data.Length);
                await _stream.FlushAsync();
                BytesSent?.Invoke(4 + data.Length);
            }
            catch (Exception ex)
            {
                Error?.Invoke(ex);
                Disconnect();
            }
            finally
            {
                _sendLock.Release();
            }
        }

        public void Disconnect()
        {
            Interlocked.Exchange(ref _pendingListener, null)?.Stop();
            _isConnected = false;
            _cts?.Cancel();
            _stream?.Close();
            _tcpClient?.Close();
            Disconnected?.Invoke();
        }

        public void Dispose()
        {
            Disconnect();
            _cts?.Dispose();
            _tcpClient?.Dispose();
            _stream?.Dispose();
        }

        private void Activate(Stream stream)
        {
            _stream = stream;
            _isConnected = true;
            _cts = new CancellationTokenSource();
            Connected?.Invoke();
            Task.Run(() => ReceiveLoop(_cts.Token));
        }

        private async Task ReceiveLoop(CancellationToken token)
        {
            byte[] lenBuf = new byte[4];
            int consecutiveHandlerFailures = 0;
            while (!token.IsCancellationRequested && IsConnected)
            {
                NetworkMessage message;
                try
                {
                    if (!await ReadExact(lenBuf, 4, token)) break;
                    int len = BitConverter.ToInt32(lenBuf, 0);
                    if (len <= 0)
                    {
                        Error?.Invoke(new FramingException(len,
                            $"Outer frame length was {len}; stream sync is lost, disconnecting."));
                        break;
                    }

                    byte[] msgBuf = new byte[len];
                    if (!await ReadExact(msgBuf, len, token)) break;

                    BytesReceived?.Invoke(4 + len);
                    message = NetworkMessage.Deserialize(msgBuf);

                    if (!Enum.IsDefined(typeof(MessageType), message.Type))
                    {
                        UnknownMessageTypeSkipped?.Invoke((byte)message.Type);
                        continue;
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { Error?.Invoke(ex); break; }

                // A well-formed message reached us; whatever happens dispatching it to
                // subscribers is a handler bug, not a transport failure. The connection is
                // fine, so it stays open and the loop keeps reading -- unless the handler is
                // stuck failing on every message, in which case that's no longer distinguishable
                // from a dead session and is escalated the same way a transport error would be.
                try
                {
                    MessageReceived?.Invoke(message);
                    consecutiveHandlerFailures = 0;
                }
                catch (Exception ex)
                {
                    consecutiveHandlerFailures++;
                    HandlerError?.Invoke(ex);

                    if (consecutiveHandlerFailures >= MaxConsecutiveHandlerFailures)
                    {
                        Error?.Invoke(new RepeatedHandlerFailureException(consecutiveHandlerFailures, ex,
                            $"A message handler failed on {consecutiveHandlerFailures} consecutive messages; " +
                            "treating the session as stuck and disconnecting."));
                        break;
                    }
                }
            }
            Disconnect();
        }

        private async Task<bool> ReadExact(byte[] buf, int length, CancellationToken token)
        {
            if (_stream == null) return false;
            int total = 0;
            while (total < length)
            {
                int read = await _stream.ReadAsync(buf, total, length - total, token);
                if (read == 0) return false;
                total += read;
            }
            return true;
        }

        // Trust-on-first-use: pin the leaf cert's SHA-256 fingerprint on first connection to a
        // given host:port, then require an exact match on every later connection. Chain/name
        // errors from the (self-signed) server cert are deliberately ignored — the fingerprint
        // comparison against the pin store is the only trust decision made here.
        private bool ValidatePin(string key, X509Certificate? certificate, out Exception? failure)
        {
            failure = null;

            if (certificate == null)
            {
                failure = new CertificateMissingException(key, $"No certificate was presented by '{key}'.");
                return false;
            }

            string fingerprint = Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));

            string? pinned;
            try
            {
                pinned = _pinStore.TryGetPin(key);
            }
            catch (CertificatePinStoreCorruptedException ex)
            {
                failure = ex;
                return false;
            }

            if (pinned == null)
            {
                _pinStore.Pin(key, fingerprint);
                return true;
            }

            if (!string.Equals(pinned, fingerprint, StringComparison.OrdinalIgnoreCase))
            {
                failure = new CertificatePinMismatchException(key, pinned, fingerprint,
                    $"Certificate fingerprint for '{key}' does not match the pinned value. " +
                    "This may indicate a MITM attack, or the host legitimately reinstalled/regenerated " +
                    $"its certificate — use {nameof(TcpTransport)}.{nameof(ForgetPin)} to re-trust it.");
                return false;
            }

            return true;
        }

        private static readonly string CertPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PixelWizardConnect", "transport.pfx");

        private static readonly string CertPassword = "pixelwizard-transport";

        private static readonly object CertLock = new();

        private static X509Certificate2 GetOrCreateSelfSignedCert() => GetOrCreateSelfSignedCert(CertPath);

        // Serialised: listeners starting together must not each mint a key -- the host would
        // present one certificate while the file (and every later listen) holds another, and on
        // Windows the losing writer fails outright. The temp-then-move write means no reader
        // ever loads a half-written file.
        internal static X509Certificate2 GetOrCreateSelfSignedCert(string path)
        {
            lock (CertLock)
            {
                return LoadOrCreate(path);
            }
        }

        private static X509Certificate2 LoadOrCreate(string path)
        {
            if (File.Exists(path))
            {
                try { return X509CertificateLoader.LoadPkcs12FromFile(path, CertPassword, X509KeyStorageFlags.Exportable); }
                catch { /* regenerate */ }
            }

            using var rsa = RSA.Create(2048);
            var req = new CertificateRequest("CN=PixelWizardTransport", rsa,
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            req.CertificateExtensions.Add(new X509KeyUsageExtension(
                X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
            req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));

            var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes(tmp, cert.Export(X509ContentType.Pfx, CertPassword));
            File.Move(tmp, path, overwrite: true);
            return X509CertificateLoader.LoadPkcs12FromFile(path, CertPassword, X509KeyStorageFlags.Exportable);
        }
    }
}
