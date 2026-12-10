using System;
using System.IO;
using System.Text;

namespace PixelWizard.Protocol
{
    /// <summary>Current v2 wire-protocol version, exchanged in Hello. Bump on any change to
    /// message layout that isn't itself skippable via the unknown-type envelope.</summary>
    public static class ProtocolVersions
    {
        public const byte Current = 2;
    }

    /// <summary>
    /// What a peer can be sent. Full is today's only implementation (desktop, IInputInjector
    /// always present). ShareOnly exists so a peer that cannot inject input -- concretely, a
    /// phone with no mouse/keyboard, which the current always-present IInputInjector model
    /// can't express -- can say so up front, instead of a viewer discovering it by sending
    /// input messages into the void. Nothing in this codebase produces ShareOnly yet
    /// (that's the Phase 8 Flutter client); this only makes it representable and respected.
    /// </summary>
    public enum PeerRole : byte
    {
        Full = 1,
        ShareOnly = 2
    }

    public static class PeerRoleExtensions
    {
        public static bool AcceptsInput(this PeerRole role) => role == PeerRole.Full;
    }

    /// <summary>Codecs a peer can decode. Flags so future codecs add a bit, not a wire
    /// change. Jpeg is the media-jpeg message path every peer has. H264 (P4.8) is an H.264 video
    /// track, offered only by a WebRTC peer whose FFmpeg loaded and whose encoder (host) or decoder
    /// (viewer) opened; a Hello from a build that predates the bit carries Jpeg alone, which is
    /// exactly "JPEG only", so no version bump is needed.</summary>
    [Flags]
    public enum SupportedCodecs : byte
    {
        None = 0,
        Jpeg = 1,
        H264 = 2
    }

    /// <summary>Collaboration/AI capabilities, the optional fifth Hello byte. Bits 4-7 are reserved: sent as 0, ignored on receipt.</summary>
    [Flags]
    public enum PeerFeatures : byte
    {
        None = 0,
        Annotations = 1,
        FreezeFrame = 2,
        Bookmarks = 4,
        AiCopilot = 8
    }

    /// <summary>
    /// Pre-handshake capability announcement, sent by the connecting viewer and answered by
    /// the host with HelloAck carrying the same shape. Fixed-width, 4 bytes -- unlike
    /// NetworkMessage/ScreenDelta/StreamFrame, nothing here is length-prefixed, so there is no
    /// truncatable-length field to bound-check: BinaryReader.ReadByte already throws
    /// EndOfStreamException on a short buffer, which is exactly the malformed-input behavior
    /// we want (throw, don't misparse) with no extra code needed.
    /// </summary>
    public class HelloMessage
    {
        public byte ProtocolVersion { get; set; }
        public PeerRole Role { get; set; }
        public SupportedCodecs Codecs { get; set; }
        public byte MaxConcurrentStreams { get; set; }
        /// <summary>Written as an optional fifth byte only when not None, so a Hello without features stays byte-identical to the 4-byte form.</summary>
        public PeerFeatures Features { get; set; }

        private const byte KnownFeatureBits = 0x0F;

        public byte[] Serialize()
        {
            using var ms = new MemoryStream();
            using var writer = new BinaryWriter(ms);
            writer.Write(ProtocolVersion);
            writer.Write((byte)Role);
            writer.Write((byte)Codecs);
            writer.Write(MaxConcurrentStreams);
            byte features = (byte)((byte)Features & KnownFeatureBits);
            if (features != 0) writer.Write(features);
            return ms.ToArray();
        }

        public static HelloMessage Deserialize(byte[] buffer)
        {
            using var ms = new MemoryStream(buffer);
            using var reader = new BinaryReader(ms);
            var hello = new HelloMessage
            {
                ProtocolVersion = reader.ReadByte(),
                Role = (PeerRole)reader.ReadByte(),
                Codecs = (SupportedCodecs)reader.ReadByte(),
                MaxConcurrentStreams = reader.ReadByte()
            };
            if (ms.Position < ms.Length)
                hello.Features = (PeerFeatures)(reader.ReadByte() & KnownFeatureBits);
            return hello;
        }

        /// <summary>True when both peers advertise <paramref name="feature"/>.</summary>
        public static bool BothSupport(HelloMessage local, HelloMessage? remote, PeerFeatures feature) =>
            remote != null && (local.Features & remote.Features & feature) == feature;
    }

    public enum HelloRejectReason : byte
    {
        VersionMismatch = 1,
        IncompatibleCapabilities = 2
    }

    /// <summary>
    /// Sent instead of HelloAck when negotiation fails, so the rejected peer gets an explicit,
    /// human-readable reason rather than a bare disconnect. Message is length-prefixed and
    /// gets the same truncation/negative-length bounds check as every other length-prefixed
    /// field in this protocol (see NetworkMessage.Deserialize).
    /// </summary>
    public class HelloRejectedMessage
    {
        public HelloRejectReason Reason { get; set; }
        public string Message { get; set; } = "";

        public byte[] Serialize()
        {
            using var ms = new MemoryStream();
            using var writer = new BinaryWriter(ms);
            writer.Write((byte)Reason);
            byte[] messageBytes = Encoding.UTF8.GetBytes(Message);
            writer.Write(messageBytes.Length);
            writer.Write(messageBytes);
            return ms.ToArray();
        }

        public static HelloRejectedMessage Deserialize(byte[] buffer)
        {
            using var ms = new MemoryStream(buffer);
            using var reader = new BinaryReader(ms);
            var reason = (HelloRejectReason)reader.ReadByte();
            int length = reader.ReadInt32();

            long remaining = ms.Length - ms.Position;
            if (length < 0 || length > remaining)
                throw new InvalidDataException(
                    $"HelloRejected declared message length {length}, but only {remaining} byte(s) remain in the buffer.");

            return new HelloRejectedMessage
            {
                Reason = reason,
                Message = Encoding.UTF8.GetString(reader.ReadBytes(length))
            };
        }
    }

    /// <summary>
    /// Pure negotiation logic, factored out of dispatch code so it's unit-testable without a
    /// socket or UI dispatcher. Returns null for "accepted", or the reason to reject with.
    /// </summary>
    public static class HelloNegotiator
    {
        public static HelloRejectReason? Evaluate(HelloMessage local, HelloMessage remote)
        {
            if (remote.ProtocolVersion != local.ProtocolVersion)
                return HelloRejectReason.VersionMismatch;

            if ((remote.Codecs & local.Codecs) == SupportedCodecs.None)
                return HelloRejectReason.IncompatibleCapabilities;

            return null;
        }

        /// <summary>True when both peers advertise H.264. Whether the session actually uses it also needs a
        /// transport that carries a video track (WebRTC); everything else stays on media-jpeg.</summary>
        public static bool BothSupportH264(HelloMessage local, HelloMessage remote) =>
            (local.Codecs & remote.Codecs & SupportedCodecs.H264) != SupportedCodecs.None;
    }

    /// <summary>
    /// Detects the one positive, wire-level signal that a peer predates Hello negotiation
    /// entirely, factored out as a pure function for the same reason as
    /// <see cref="HelloNegotiator"/>: unit-testable without a socket or UI dispatcher.
    /// </summary>
    /// <remarks>
    /// A v1 peer's very first message is always <see cref="MessageType.Handshake"/> -- v1 has
    /// no concept of Hello at all, so it never sends one. Receiving exactly that type where
    /// Hello was expected is a specific, positive identification of "this peer is v1", distinct
    /// from an arbitrary malformed/unrecognized first message (which stays a generic bad-hello
    /// failure -- not every wrong first message means "v1", only this one does).
    /// </remarks>
    public static class HelloCompatibility
    {
        public static bool LooksLikeV1Peer(MessageType firstMessageReceived) =>
            firstMessageReceived == MessageType.Handshake;
    }
}
