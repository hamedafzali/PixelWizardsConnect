using System;

namespace PixelWizard.Core.Interfaces
{
    /// <summary>
    /// Optional capability of a transport that can rebuild its link after a network change (P7.2, WebRTC only).
    /// While <see cref="IsRecovering"/> the transport is not connected: it sends nothing and delivers nothing.
    /// A successful recovery is a brand-new transport from the session's point of view: <see cref="ISessionTransport.Connected"/>
    /// fires again, so the session redoes its handshake and the host must approve again. The old link's approval is never carried over.
    /// </summary>
    public interface IRecoverableTransport
    {
        /// <summary>True from <see cref="LinkLost"/> until the transport reconnects or gives up.</summary>
        bool IsRecovering { get; }

        /// <summary>The link failed mid-session and recovery began. The argument is a short technical reason (no secrets).</summary>
        event Action<string>? LinkLost;

        /// <summary>
        /// Recovery ended without a link (window expired, rejoin rejected, or the peer is gone). The argument is a plain
        /// message for the user; <see cref="ISessionTransport.Disconnected"/> follows.
        /// </summary>
        event Action<string>? RecoveryFailed;
    }
}
