namespace PixelWizard.Protocol
{
    public enum MessageType : byte
    {
        // Signaling
        RegisterHost = 1,
        HostRegistered = 2,
        ConnectToHost = 3,
        HostConnected = 4,
        ConnectionFailed = 5,
        Disconnect = 6,

        // Screen
        ScreenDelta = 10,
        FullScreen = 11,
        ScreenSize = 12,

        // Input
        MouseMove = 20,
        MouseClick = 21,
        KeyPress = 22,
        KeyRelease = 23,
        MouseButtonDown = 24,
        MouseButtonUp   = 25,
        MouseWheel      = 26,

        // Health
        Ping = 30,
        Pong = 31,
        QualityPreset = 32,

        // Handshake
        Handshake       = 40,
        HandshakeOk     = 41,
        HandshakeFailed = 42,

        // Clipboard
        ClipboardText = 50,

        // Chat
        ChatMessage = 60,

        // Protocol v2: identified stream frame (screen/camera/overlay)
        StreamFrame = 80,

        // Protocol v2: capability negotiation, before Handshake
        Hello         = 70,
        HelloAck      = 71,
        HelloRejected = 72,

        // Phase 5: collaboration (Control plane, gated by the Hello Features byte)
        AnnotationOp = 90,
        FreezeFrame  = 91,
        BookmarkOp   = 100,
        TimelineMarker = 101,

        // Phase 6: AI copilot (Control plane, gated by PeerFeatures.AiCopilot)
        AiConsentRequest  = 110,
        AiConsentDecision = 111,
        AiConsentRevoked  = 112,
        AiContext         = 113,
        AiSummaryOffer    = 114
    }
}
