/// Wire message types (docs/PROTOCOL.md "Message types").
library;

/// Which data channel a message travels on over WebRTC.
enum MessagePlane { control, media }

/// Every message type this build recognises. A frame whose type byte is not here
/// is an "unknown type": skipped, never an error.
enum MessageType {
  registerHost(1),
  hostRegistered(2),
  connectToHost(3),
  hostConnected(4),
  connectionFailed(5),
  disconnect(6),
  screenDelta(10),
  fullScreen(11),
  screenSize(12),
  mouseMove(20),
  mouseClick(21),
  keyPress(22),
  keyRelease(23),
  mouseButtonDown(24),
  mouseButtonUp(25),
  mouseWheel(26),
  ping(30),
  pong(31),
  qualityPreset(32),
  handshake(40),
  handshakeOk(41),
  handshakeFailed(42),
  clipboardText(50),
  chatMessage(60),
  hello(70),
  helloAck(71),
  helloRejected(72),
  streamFrame(80),
  annotationOp(90),
  freezeFrame(91),
  bookmarkOp(100),
  timelineMarker(101),
  aiConsentRequest(110),
  aiConsentDecision(111),
  aiConsentRevoked(112),
  aiContext(113),
  aiSummaryOffer(114);

  const MessageType(this.value);

  final int value;

  static final Map<int, MessageType> _byValue = {
    for (final t in MessageType.values) t.value: t,
  };

  /// The type for [value], or null when this build does not know it.
  static MessageType? fromValue(int value) => _byValue[value];

  /// Static property of the type: media types use the `media-jpeg` channel,
  /// everything else (including unknown types) the `control` channel.
  MessagePlane get plane => switch (this) {
        MessageType.screenDelta ||
        MessageType.fullScreen ||
        MessageType.streamFrame =>
          MessagePlane.media,
        _ => MessagePlane.control,
      };

  /// Remote input (mouse, keyboard, wheel): values 20-26. The mobile client
  /// never processes and never sends these.
  bool get isInput => isInputTypeValue(value);

  /// AI copilot messages (110-114). The mobile client implements no AI and drops
  /// them.
  bool get isAi => isAiTypeValue(value);

  /// Collaboration messages (annotations, freeze, bookmarks, markers).
  bool get isCollaboration =>
      this == MessageType.annotationOp ||
      this == MessageType.freezeFrame ||
      this == MessageType.bookmarkOp ||
      this == MessageType.timelineMarker;
}

/// Input range check on the raw byte, valid even for values this build does not
/// name.
bool isInputTypeValue(int value) => value >= 20 && value <= 26;

/// AI range check on the raw byte (110-114).
bool isAiTypeValue(int value) => value >= 110 && value <= 114;

/// Channel label for a plane (docs/PROTOCOL.md "WebRTC data-channel framing").
String channelLabelFor(MessagePlane plane) => switch (plane) {
      MessagePlane.control => 'control',
      MessagePlane.media => 'media-jpeg',
    };
