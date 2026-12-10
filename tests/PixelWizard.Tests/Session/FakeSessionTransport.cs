using System;
using System.Threading.Tasks;
using PixelWizard.Core.Interfaces;
using PixelWizard.Protocol;

namespace PixelWizard.Tests.Session;

/// <summary>
/// In-memory <see cref="ISessionTransport"/> double: no sockets, just lets a test fire each
/// transport event directly and record calls made through the interface's methods. Used to
/// prove HostSession/ViewerSession forward transport events untouched (T9.1's behavioral
/// gate) without needing a real socket pair.
/// </summary>
public class FakeSessionTransport : ITcpSessionTransport
{
    public bool IsConnected { get; set; }

    public event Action<NetworkMessage>? MessageReceived;
    public event Action? Connected;
    public event Action? Disconnected;
    public event Action<Exception>? Error;
    public event Action<Exception>? HandlerError;
    public event Action<int>? BytesReceived;
    public event Action<int>? BytesSent;

    public int DisconnectCallCount { get; private set; }
    public bool Disposed { get; private set; }
    public NetworkMessage? LastSentMessage { get; private set; }
    /// <summary>Every message passed to <see cref="SendMessageAsync"/>, in order.</summary>
    public System.Collections.Generic.List<NetworkMessage> SentMessages { get; } = new();
    public (string Host, int Port, bool UseTls)? LastConnectArgs { get; private set; }
    public (int Port, bool UseTls)? LastStartServerArgs { get; private set; }

    public void RaiseMessageReceived(NetworkMessage msg) => MessageReceived?.Invoke(msg);
    public void RaiseConnected() => Connected?.Invoke();
    public void RaiseDisconnected() => Disconnected?.Invoke();
    public void RaiseError(Exception ex) => Error?.Invoke(ex);
    public void RaiseHandlerError(Exception ex) => HandlerError?.Invoke(ex);
    public void RaiseBytesReceived(int n) => BytesReceived?.Invoke(n);
    public void RaiseBytesSent(int n) => BytesSent?.Invoke(n);

    public Task ConnectAsync(string host, int port, bool useTls = true)
    {
        LastConnectArgs = (host, port, useTls);
        return Task.CompletedTask;
    }

    // When set, StartServerAsync doesn't complete until the test completes this -- mirrors
    // TcpTransport, whose StartServerAsync only returns once a client connects.
    public TaskCompletionSource<bool>? StartServerGate { get; set; }

    // When set, StartServerAsync faults at once, as TcpTransport does for a port it can't bind.
    public Exception? BindFailure { get; set; }

    public Task StartServerAsync(int port, bool useTls = true)
    {
        LastStartServerArgs = (port, useTls);
        if (BindFailure != null) return Task.FromException(BindFailure);
        return StartServerGate?.Task ?? Task.CompletedTask;
    }

    /// <summary>Optional hook run for every sent message (used to link two fakes into a pair).</summary>
    public Action<NetworkMessage>? OnSend { get; set; }

    public Task SendMessageAsync(NetworkMessage message)
    {
        LastSentMessage = message;
        SentMessages.Add(message);
        OnSend?.Invoke(message);
        return Task.CompletedTask;
    }

    public void Disconnect() => DisconnectCallCount++;

    public void Dispose() => Disposed = true;
}
