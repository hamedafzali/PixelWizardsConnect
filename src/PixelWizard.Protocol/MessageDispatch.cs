using System;

namespace PixelWizard.Protocol
{
    /// <summary>
    /// What a viewer does with a message received from the host, once Hello/Handshake are
    /// complete. Pure classification of <see cref="MessageType"/> -- it is a property of the
    /// type, not of any connection state, exactly like <see cref="MessageTypeExtensions.GetPlane"/>.
    /// This exists so the dispatch decision in a session/view-model can be unit tested without a
    /// socket or a UI dispatcher: the classification is exhaustively covered, and the side
    /// effects that follow each category are exercised separately (build/run + manual/smoke
    /// verification), not blended into the same untestable switch.
    /// </summary>
    public enum ViewerDispatchAction
    {
        ApplyFullScreen,
        ApplyScreenDelta,
        HostHelloAck,
        HostHelloRejected,
        HandshakeAcknowledged,
        HandshakeRejected,
        LatencyPong,
        Clipboard,
        Chat,
        Ignored
    }

    /// <summary>
    /// What a host does with a message received from a viewer, once Hello/Handshake are
    /// complete. Same rationale as <see cref="ViewerDispatchAction"/>.
    /// </summary>
    public enum HostDispatchAction
    {
        MouseMove,
        MouseClick,
        MouseButtonDown,
        MouseButtonUp,
        MouseWheel,
        KeyPress,
        KeyRelease,
        PingReply,
        QualityChanged,
        Clipboard,
        Chat,
        Ignored
    }

    /// <summary>
    /// Which collaboration handler a message goes to, on either side. Kept apart from
    /// <see cref="HostDispatchAction"/>/<see cref="ViewerDispatchAction"/> on purpose: those classify the
    /// pre-Phase-5 types and stay Ignored for the new ones; collaboration is additionally gated on the
    /// negotiated Hello Features bit, which a pure type classification cannot know.
    /// </summary>
    public enum CollaborationDispatchAction
    {
        None,
        Annotation,
        Freeze,
        Bookmark,
        Marker,
        AiConsentRequest,
        AiConsentDecision,
        AiConsentRevoked,
        AiContext,
        AiSummaryOffer
    }

    public static class MessageDispatch
    {
        public static CollaborationDispatchAction ClassifyCollaboration(MessageType type) => type switch
        {
            MessageType.AnnotationOp => CollaborationDispatchAction.Annotation,
            MessageType.FreezeFrame => CollaborationDispatchAction.Freeze,
            MessageType.BookmarkOp => CollaborationDispatchAction.Bookmark,
            MessageType.TimelineMarker => CollaborationDispatchAction.Marker,
            MessageType.AiConsentRequest => CollaborationDispatchAction.AiConsentRequest,
            MessageType.AiConsentDecision => CollaborationDispatchAction.AiConsentDecision,
            MessageType.AiConsentRevoked => CollaborationDispatchAction.AiConsentRevoked,
            MessageType.AiContext => CollaborationDispatchAction.AiContext,
            MessageType.AiSummaryOffer => CollaborationDispatchAction.AiSummaryOffer,
            _ => CollaborationDispatchAction.None
        };

        /// <summary>True for the AI copilot messages (110-114), which the sessions route to the AI handlers, not the collaboration endpoint.</summary>
        public static bool IsAiMessage(CollaborationDispatchAction a) => RequiredFeature(a) == PeerFeatures.AiCopilot;

        /// <summary>The Hello feature bit a collaboration action requires.</summary>
        public static PeerFeatures RequiredFeature(CollaborationDispatchAction action) => action switch
        {
            CollaborationDispatchAction.Annotation => PeerFeatures.Annotations,
            CollaborationDispatchAction.Freeze => PeerFeatures.FreezeFrame,
            CollaborationDispatchAction.Bookmark or CollaborationDispatchAction.Marker => PeerFeatures.Bookmarks,
            CollaborationDispatchAction.AiConsentRequest or CollaborationDispatchAction.AiConsentDecision
                or CollaborationDispatchAction.AiConsentRevoked or CollaborationDispatchAction.AiContext
                or CollaborationDispatchAction.AiSummaryOffer => PeerFeatures.AiCopilot,
            _ => PeerFeatures.None
        };

        public static ViewerDispatchAction ClassifyForViewer(MessageType type) => type switch
        {
            MessageType.FullScreen => ViewerDispatchAction.ApplyFullScreen,
            MessageType.ScreenDelta => ViewerDispatchAction.ApplyScreenDelta,
            MessageType.HelloAck => ViewerDispatchAction.HostHelloAck,
            MessageType.HelloRejected => ViewerDispatchAction.HostHelloRejected,
            MessageType.HandshakeOk => ViewerDispatchAction.HandshakeAcknowledged,
            MessageType.HandshakeFailed => ViewerDispatchAction.HandshakeRejected,
            MessageType.Pong => ViewerDispatchAction.LatencyPong,
            MessageType.ClipboardText => ViewerDispatchAction.Clipboard,
            MessageType.ChatMessage => ViewerDispatchAction.Chat,
            _ => ViewerDispatchAction.Ignored
        };

        public static HostDispatchAction ClassifyForHost(MessageType type) => type switch
        {
            MessageType.MouseMove => HostDispatchAction.MouseMove,
            MessageType.MouseClick => HostDispatchAction.MouseClick,
            MessageType.MouseButtonDown => HostDispatchAction.MouseButtonDown,
            MessageType.MouseButtonUp => HostDispatchAction.MouseButtonUp,
            MessageType.MouseWheel => HostDispatchAction.MouseWheel,
            MessageType.KeyPress => HostDispatchAction.KeyPress,
            MessageType.KeyRelease => HostDispatchAction.KeyRelease,
            MessageType.Ping => HostDispatchAction.PingReply,
            MessageType.QualityPreset => HostDispatchAction.QualityChanged,
            MessageType.ClipboardText => HostDispatchAction.Clipboard,
            MessageType.ChatMessage => HostDispatchAction.Chat,
            _ => HostDispatchAction.Ignored
        };
    }
}
