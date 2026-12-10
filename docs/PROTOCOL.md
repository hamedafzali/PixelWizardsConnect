# PixelWizard Connect — Wire Protocol (v2)

This is the reference for the `NetworkMessage`/`TcpTransport` binary protocol used between
desktop peers (and, from Phase 8, the Flutter mobile client). It is meant to be complete
enough to implement a client from without reading the C#.

It does **not** cover the browser viewer's WebSocket protocol (`WebSocketHostServer.cs`) — that
is a separate, simpler, one-way tag-byte format with no version negotiation, untouched by any
of the v2 work described here. See the "Browser viewer" section at the end for its shape.

## Transport framing

Every message is sent as:

```
[4-byte outer length, little-endian, signed int32][frame bytes]
```

`outer length` is the byte length of everything that follows it (the frame). It is not
optional and not zero for any valid message — a `NetworkMessage` frame is always at least
13 bytes (type + timestamp + inner length). An outer length that is zero or negative means
stream sync is lost; the connection is unrecoverable and closes immediately
(`PixelWizard.Transport.FramingException`).

The frame itself is:

```
[1-byte MessageType][8-byte timestamp, little-endian long, DateTime.Ticks][4-byte inner data length, little-endian int32][data]
```

`data` is `MessageType`-specific; see the table below.

### Unknown message types

A frame with **valid framing and length** but a `MessageType` byte this build doesn't
recognize is **not** an error. The receiver reads and discards the payload and continues
processing the connection. This is what lets a v2 peer add a new message type without every
other peer needing to update in lockstep. It fires `TcpTransport.UnknownMessageTypeSkipped`,
distinct from `Error`/disconnect — the two failure modes must never be collapsed:

| Situation | Outcome |
|---|---|
| Bad/negative outer length | Unrecoverable — `FramingException`, disconnect |
| Malformed inner length (declares more than remains) | Unrecoverable — `InvalidDataException`, disconnect |
| Unrecognized `MessageType`, otherwise well-framed | Recoverable — payload discarded, session continues |

This tolerance applies **after** the Hello/Handshake negotiation below completes. Before
negotiation completes, both peers are strict: anything other than the exact expected next
message (`Hello`, then `Handshake`) disconnects immediately. Negotiation is the one place
where "unknown" isn't tolerated, because there is nothing yet to negotiate leniency about.

## WebRTC data-channel framing

Over WebRTC (Phase 4, `PixelWizard.Transport.WebRtc.WebRtcTransport`) the 4-byte outer length is
**not** sent: an RTCDataChannel already delimits messages. The frame above (type, timestamp, inner
length, data) is the logical message, and it is split into data-channel messages of the form:

```
[1-byte chunk header: 0 = last chunk, 1 = more chunks follow][at most 16384 bytes of the frame]
```

A frame of up to 16384 bytes is one data-channel message with header 0. A larger one is several
messages with header 1 and a final one with header 0. The receiver concatenates the bodies until it
sees header 0, then parses the result as one frame. A reassembled frame over 64 MiB closes the
connection. Chunking keeps a 1 MB JPEG frame independent of the peer's SCTP max-message-size.

The offerer (the host) creates two reliable, ordered channels before its offer, so the answerer
receives both through `ondatachannel`:

| Label | Carries |
|---|---|
| `control` | Every Control-plane message type (`MessageTypeExtensions.GetPlane`): Hello, handshake, consent, input, chat, Ping/Pong, … |
| `media-jpeg` | Every Media-plane message type (JPEG frames and deltas), so a large frame never queues in front of a control message |

Each channel reassembles independently. Order is guaranteed within a channel, not across the two.

When both peers advertise `SupportedCodecs.H264` in Hello, video goes on an RTP video track instead
of `media-jpeg`: H.264 payload type 96 with fmtp
`level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f` (Constrained Baseline 3.1),
Annex-B access units with SPS/PPS in-band (no `sprop-parameter-sets`), and RTCP PLI (or FIR) to request a keyframe. The
host writes nothing to the track until it has approved the viewer (`HostSession.Approve`).

## Negotiation sequence

On connect, the viewer is the first speaker. The full sequence for a healthy connection:

```
viewer                          host
  |--------- Hello ------------->|   (protocol version, codecs, max streams, role)
  |<-------- HelloAck -----------|   (host's own Hello, symmetric shape)
  |--------- Handshake --------->|   (session secret)
  |<-------- HandshakeOk --------|
  |                               |
  |<===== ordinary traffic =====>|
```

If Hello negotiation fails, the host replies `HelloRejected` (reason + human-readable message)
and disconnects instead of `HelloAck`. If the session secret is wrong, the host replies
`HandshakeFailed` and disconnects instead of `HandshakeOk`. Anything other than the expected
next message at either step is treated as a protocol violation and disconnects immediately
with no reply.

### Hello / HelloAck payload (4 bytes, fixed-width)

```
[1 byte ProtocolVersion][1 byte Role][1 byte Codecs][1 byte MaxConcurrentStreams]
```

- **ProtocolVersion**: `2` for this revision (`ProtocolVersions.Current`). Compared for exact
  equality — see version-compatibility rules below.
- **Role**: `1` = `Full` (can receive and act on input messages), `2` = `ShareOnly` (has no
  input surface — e.g. a phone with no mouse/keyboard). A viewer that receives `ShareOnly` in
  `HelloAck` must not send input messages to that host; it is not an error to do so (they are
  simply meaningless and ignored), but a well-behaved peer suppresses them so as not to send
  into the void. Nothing in the current desktop codebase advertises `ShareOnly` — it always has
  `IInputInjector` available — but a viewer must handle receiving it, since a future mobile
  host will.
- **Codecs**: bit flags, `1` = `Jpeg`, `2` = `H264`. `H264` means an H.264 video track and is
  advertised only by a WebRTC peer whose FFmpeg loaded and whose encoder (host) or decoder (viewer)
  opened; a peer that predates the bit sends `1` and is treated as JPEG only. Media uses H.264 only
  when both peers set the bit and the transport carries a video track; otherwise it stays on the
  JPEG messages. `0` (`None`) is valid and means "no codec support to
  advertise" — it is not malformed, just guaranteed to fail negotiation (see below).
- **MaxConcurrentStreams**: a byte is enough headroom (256) for any realistic combination of
  screen/camera/overlay streams; this is not a hard architectural ceiling, just the field
  width chosen for this version.

There is no length-prefixed field in `Hello`, so there is no truncatable-length attack
surface here the way there is elsewhere — a short buffer throws `EndOfStreamException` from
`BinaryReader` with no extra bounds-checking code needed.

### HelloRejected payload

```
[1 byte HelloRejectReason][4-byte message length, little-endian int32][UTF-8 message bytes]
```

`HelloRejectReason`: `1` = `VersionMismatch`, `2` = `IncompatibleCapabilities` (no codec in
common). The message length is bounds-checked exactly like every other length-prefixed field
in this protocol (declared length must not exceed remaining buffer, and must not be negative).

### Version-compatibility rules

- Negotiation requires **exact** `ProtocolVersion` equality. There is no partial-compatibility
  table in Phase 1 — a v2 peer meeting a v3 peer (or vice versa) gets `HelloRejected` with
  `VersionMismatch` and a message naming both versions, then disconnects. What the user sees:
  a specific rejection reason surfaced through `Status`/`HostStatus`, not a bare dropped
  connection.
- **v1 peers (pre-Hello builds) cannot interoperate with v2 at all**, and this is by design,
  not an oversight. No real v1 peers are deployed today (this is a pre-1.0 solo prototype), so
  restoring interop was judged not worth building. What matters from Phase 8 onward — once a
  Flutter client ships to app stores and users can be running old versions for months — is that
  this boundary **fails comprehensibly instead of opaquely**. A future client implementer needs
  to know exactly how "the other peer is just old" is recognized and what the user is told,
  because that is a real, supportable state, not a bug to chase.

  This is a **third, distinct failure case** — not an unknown message type (the type is
  perfectly well-formed and recognized), and not a framing error (the frame is intact). It is a
  version-boundary violation, detected and reported as its own thing:

  - **v2 host meeting a v1 viewer (detected, symmetric confidence: definitive).** A v1 viewer's
    first message is always `Handshake`, sent immediately on connect — v1 has no concept of
    `Hello` at all, so it never sends one. A v2 host receiving exactly `Handshake` where `Hello`
    was expected treats this as a positive identification of "this peer is v1", handled in
    `PixelWizard.Protocol.HelloCompatibility.LooksLikeV1Peer` and surfaced through
    `HostStatus`/`Status` as *"Viewer is running an older, incompatible version — please update
    it"* — not the generic "Bad hello" text used for any other unexpected first message. The
    connection is closed the same way any other pre-negotiation violation is (immediate
    disconnect, no reply sent) — only the message shown to the user differs.
  - **v2 viewer meeting a v1 host (best-effort only, not definitive).** This direction cannot be
    positively detected with today's structure. A v1 host's own pre-Hello dispatch gate sees the
    viewer's `Hello` as an unrecognized type and disconnects immediately with **zero bytes sent
    back** — there is no v1-shaped reply for the viewer to identify, because replying at all
    would require the v1 host to understand `Hello`, which is exactly what it doesn't. The
    viewer can only observe "I sent `Hello`, and the connection closed before anything came
    back" — a state that an ordinary mid-connect network failure produces identically, so this
    is a heuristic, not a proof. The viewer surfaces it with deliberately hedged wording,
    *"Disconnected — the host may be running an older, incompatible version"*, only when no
    reply of any kind arrived between sending `Hello` and the disconnect firing. Reaching a
    definitive signal here would need v1 itself to change (not possible — it isn't being
    updated) or richer failure signaling from the transport layer, which is Phase 2/4 scope.

## Message types

| Type | Value | Plane | Payload |
|---|---|---|---|
| `RegisterHost` | 1 | Control | router-specific |
| `HostRegistered` | 2 | Control | router-specific |
| `ConnectToHost` | 3 | Control | router-specific |
| `HostConnected` | 4 | Control | router-specific |
| `ConnectionFailed` | 5 | Control | router-specific |
| `Disconnect` | 6 | Control | (none) |
| `ScreenDelta` | 10 | **Media** | `ScreenDelta` (region + length-prefixed image) |
| `FullScreen` | 11 | **Media** | raw JPEG bytes directly as `Data` |
| `ScreenSize` | 12 | Control | (dimensions) |
| `MouseMove` | 20 | Control | `MouseMoveMessage` |
| `MouseClick` | 21 | Control | `MouseClickMessage` |
| `KeyPress` | 22 | Control | `KeyMessage` |
| `KeyRelease` | 23 | Control | `KeyMessage` |
| `MouseButtonDown` | 24 | Control | `MouseClickMessage` |
| `MouseButtonUp` | 25 | Control | `MouseClickMessage` |
| `MouseWheel` | 26 | Control | `MouseWheelMessage` (X, Y, DeltaX, DeltaY; deltas in 120ths of a notch, positive = up/right) |
| `Ping` | 30 | Control | echoed back as `Pong` |
| `Pong` | 31 | Control | 8-byte timestamp |
| `QualityPreset` | 32 | Control | 4-byte int index |
| `Handshake` | 40 | Control | UTF-8 session secret |
| `HandshakeOk` | 41 | Control | (none) |
| `HandshakeFailed` | 42 | Control | (none) |
| `ClipboardText` | 50 | Control | UTF-8 text |
| `ChatMessage` | 60 | Control | UTF-8 text |
| `Hello` | 70 | Control | `HelloMessage` (see above) |
| `HelloAck` | 71 | Control | `HelloMessage` (see above) |
| `HelloRejected` | 72 | Control | `HelloRejectedMessage` (see above) |
| `StreamFrame` | 80 | **Media** | `StreamFrameMessage` (see below) |
| `AnnotationOp` | 90 | Control | `AnnotationOpMessage` (implemented, Phase 5). See "Collaboration and AI messages" |
| `FreezeFrame` | 91 | Control | `FreezeFrameMessage` (implemented, Phase 5) |
| `BookmarkOp` | 100 | Control | `BookmarkOpMessage` (implemented, Phase 5) |
| `TimelineMarker` | 101 | Control | `TimelineMarkerMessage` (implemented, Phase 6) |
| `AiConsentRequest` | 110 | Control | `AiConsentRequestMessage` (implemented, Phase 6; viewer to host) |
| `AiConsentDecision` | 111 | Control | `AiConsentDecisionMessage` (implemented, Phase 6; host to viewer) |
| `AiConsentRevoked` | 112 | Control | empty (implemented, Phase 6; either direction) |
| `AiContext` | 113 | Control | `AiContextMessage` (implemented, Phase 6; host to viewer) |
| `AiSummaryOffer` | 114 | Control | `AiSummaryOfferMessage` (implemented, Phase 6; viewer to host) |

Values 90-119 are reserved for collaboration and AI messages.

"Plane" is a static property of the type (`MessageTypeExtensions.GetPlane`), not runtime
state. In Phase 1, Control and Media both travel over the same TCP connection — Phase 4 is
expected to route Media types onto a WebRTC track while Control stays on a reliable channel,
without any change to this table.

### StreamFrame payload

```
[1 byte StreamId][1 byte StreamKind][4-byte SequenceNumber, little-endian uint32]
[8-byte CaptureTimestampTicks, little-endian int64]
[4-byte X][4-byte Y][4-byte Width][4-byte Height]  (all little-endian int32)
[4-byte ImageData length, little-endian int32][ImageData]
```

`StreamKind`: `1` = `Screen`, `2` = `Camera`, `3` = `Overlay`. This labels what the pixels are
for a viewer to composite/display with; it is not identity — `StreamId` is. Multiple streams
of the same `StreamKind` are legal (not expected today, but not forbidden).

Unlike v1's dual shape (`FullScreen` carries raw bytes, `ScreenDelta` wraps a region),
`StreamFrame` always carries explicit region fields — a full-frame update sets
`X=0, Y=0, Width/Height=actual dimensions` rather than needing a second message shape.

Field-width reasoning:

- **StreamId** (byte): up to 256 concurrent streams per peer, vastly more than any
  screen+camera+overlay combination needs. Not a design ceiling, just a generous width.
- **SequenceNumber** (uint32), scoped to one stream's lifetime — a reconnect or stream
  restart resets it to 0, it does not persist across a `StreamId`'s re-use across sessions.
  At a generous 60fps it wraps only after roughly 2.3 years of continuous, uninterrupted
  capture; a 16-bit counter would wrap in a little over an hour at a modest 15fps, which a
  real support session could plausibly exceed. The extra two bytes over a `ushort` are
  negligible next to JPEG-sized payloads. Comparisons should use wraparound-safe arithmetic
  (`PixelWizard.Protocol.SequenceNumbers.Gap`) as defense in depth even though the wrap
  case is not expected to be reached in practice.
- **CaptureTimestampTicks** (int64): the same `DateTime.Ticks` epoch (`0001-01-01` UTC, 100ns
  resolution) `NetworkMessage.Timestamp` already uses, so the wire protocol has one timestamp
  convention rather than two. The extra bytes versus a 4-byte Unix-seconds/ms alternative are
  negligible next to frame payload size, and this avoids an epoch-conversion bug class.

Nothing in Phase 1 produces a real second stream — the exit criterion is that two concurrent
streams are *representable*, not that anything wires one up. That wiring is Phase 4's WebRTC
track work.

## Collaboration and AI messages (Phase 5 and Phase 6 implemented)

> **Status.** `AnnotationOp` (90), `FreezeFrame` (91), `BookmarkOp` (100) and the Hello `Features` byte
> are implemented (Phase 5). `TimelineMarker` (101) and the AI messages (110-114) are implemented
> (Phase 6) and are in the `MessageType` enum. 114 is new in Phase 6. Test vectors for the implemented messages:
> `tests/fixtures/collab/` (shared with the browser tests). Design rationale is in
> [ADR-002](ADR-002-ai-collaboration-and-timeline.md).

Values **90-119 are reserved** for collaboration and AI messages. All messages here:

- are **Control plane** (they travel on the `control` channel over WebRTC);
- are **dropped by the host before approval** (and after stop or revoke), exactly like input;
- use **little-endian** for every multi-byte integer and `float32`, and UTF-8 for text;
- use the standard `NetworkMessage` frame, with the layouts below as `data`;
- bounds-check every length-prefixed field like the rest of this protocol: a declared length that
  is negative or exceeds the remaining buffer throws a typed exception and never truncates
  silently, and a field above its stated maximum is rejected as malformed.

### Capability negotiation: the optional Hello `Features` byte

`Hello` and `HelloAck` gain an **optional trailing fifth byte**:

```
[1 ProtocolVersion][1 Role][1 Codecs][1 MaxConcurrentStreams][1 Features, optional]
```

| Bit | Value | Feature |
|---|---|---|
| 0 | 1 | Annotations |
| 1 | 2 | FreezeFrame |
| 2 | 4 | Bookmarks |
| 3 | 8 | AiCopilot |

Bits 4-7 are reserved and must be sent as 0 and ignored on receipt.

- A 4-byte Hello means `Features = 0`, and a sender writes the fifth byte **only when it is non-zero**,
  so a Hello without features is byte-identical to the 4-byte form. This is safe today: `HelloMessage.Deserialize`
  (`src/PixelWizard.Protocol/HelloMessages.cs`) reads exactly four bytes and ignores anything
  after them, so a peer that predates `Features` accepts a 5-byte Hello and reads the first four.
- A peer sends a collaboration message only when the other peer advertised the matching bit.
  Bookmark and `TimelineMarker` messages need the Bookmarks bit; the AI messages need AiCopilot.
- Unknown message types are still skipped (see "Unknown message types"), so an old peer that
  receives one anyway is unaffected.
- `ProtocolVersion` stays `2`. Nothing here changes an existing layout.

### Shared types

**FrameRef (6 bytes)**

```
[1 byte StreamId][1 byte RefKind][4-byte Value, little-endian uint32]
```

`RefKind` `1` = `StreamFrame` `SequenceNumber` (JPEG / `media-jpeg` path); `2` = RTP timestamp
(90 kHz) of the H.264 access unit.

**Author role byte** (`authorRole`, `initiatorRole`): `1` = host, `2` = viewer. This is **not**
the Hello `Role` byte (`PeerRole`: `1` = Full, `2` = ShareOnly); the values overlap but the
meanings do not. A receiver checks it against the sender's actual session role and treats a
mismatch as malformed.

**Ids (16 bytes)** are opaque. The .NET implementation writes a `Guid` in RFC 4122 (big-endian) byte
order, so the bytes read like the canonical hex string (`00112233-...` is `00 11 22 ...`).

**Pose (80 bytes)**: 16 `float32` camera transform (4x4 matrix) followed by 4 `float32`
intrinsics (fx, fy, cx, cy). Present only when the `hasPose` flag is set. Unused by the
screen-space resolver.

### AnnotationOp (90)

```
[1 op][16 id][1 authorRole][FrameRef 6]
[1 shape][1 colorIndex][1 widthPx][1 flags]
[Pose 80, only if flags bit0]
[2 pointCount, uint16][pointCount x (float32 x, float32 y)]
[2 textLen, uint16][textLen bytes UTF-8 text]
```

`op`: `1` add, `2` update, `3` remove, `4` clear-all.

Update and remove apply only to annotations the sender authored, except that the host may
remove any annotation. Clear-all removes every annotation regardless of author and may be sent by
either peer. See ADR-002 B3.

Which fields each op carries:

| op | Fields present |
|---|---|
| 1 add, 2 update | Everything above. An update replaces the whole annotation with that `id` |
| 3 remove | `[1 op][16 id]` only (17 bytes) |
| 4 clear-all | `[1 op]` only (1 byte) |

`shape`: `1` stroke, `2` arrow, `3` rectangle, `4` ellipse, `5` text, `6` laser.
`flags`: bit0 `hasPose`, bit1 `ephemeral`; other bits must be 0. Shape `6` (laser) is always
ephemeral whatever bit1 says; bit1 is ignored on other shapes in this revision. `colorIndex` indexes a fixed
palette (not an RGB value). `widthPx` is the stroke width in pixels at the host's display scale.

Receivers also reject a `colorIndex` of 6 or more (the palette has 6 colors, indexes 0-5), an unknown
`shape`, a `RefKind` other than 1 or 2, an invalid UTF-8 text, and any bytes after the last field.

Coordinates are normalized to 0..1 of the referenced frame; values outside 0..1 or NaN are
malformed. Bounds:

- `pointCount` at most 4096; a text shape has `pointCount` 1 (its anchor), a laser has at least 1.
- `textLen` at most 480 bytes and at most 120 characters (UTF-8, up to 4 bytes per character).
  `textLen` is 0 for every shape except text.
- The host must render text in one fixed style regardless of any field (see ADR-002 B3).

### FreezeFrame (91)

```
[1 state][FrameRef 6][1 initiatorRole]
```

`state`: `0` off, `1` on. For `state` 0 the `FrameRef` is zero-filled and ignored. Fixed 8 bytes.

### BookmarkOp (100)

```
[1 op][16 id][FrameRef 6][1 authorRole][8 UtcTicks, little-endian int64]
[2 labelLen, uint16][label UTF-8][2 noteLen, uint16][note UTF-8]
```

`op`: `1` add, `2` update, `3` remove. For remove only `[1 op][16 id]` is present. Update and
remove apply only to bookmarks the sender authored. `UtcTicks` is
`DateTime.Ticks` in UTC, like `NetworkMessage.Timestamp`. Bounds: `labelLen` at most 320 bytes (80
characters), `noteLen` at most 8000 bytes (2000 characters). Tags are not on the wire in this
revision.

### TimelineMarker (101)

An optional shared marker such as "issue reproduced".

```
[16 id][8 UtcTicks, little-endian int64][2 len, uint16][len bytes UTF-8 text]
```

`len` at most 320 bytes (80 characters). `id` is in RFC 4122 byte order, like `BookmarkOp`; `UtcTicks`
is range-checked like `BookmarkOp`. Either peer may send one; it needs the Bookmarks feature bit. The
receiver derives the author from the sender, never from the payload. Both peers log a `TimelineMarker`
event with the same `id`; the text goes in the event's `text` field only. A duplicate `id` is ignored.

### AiConsentRequest (110; viewer to host)

```
[1 scopes][1 providerKind][2 len, uint16][len bytes UTF-8 provider display name / host]
```

`scopes` bit flags: `1` Timeline, `2` ScreenText; at least one must be set. `providerKind`: `1`
local, `2` cloud. `len` at most 256 bytes. The host shows this text in its consent modal, so it is
untrusted display text and must be rendered as plain text.

### AiConsentDecision (111; host to viewer)

```
[1 granted][1 scopesGranted]
```

Exactly 2 bytes. `granted` is `0` or `1`. `scopesGranted` is a subset of the requested scopes, is
non-zero when `granted` is `1`, and is `0` when `granted` is `0`. In Phase 6 the host only ever grants
`Timeline`. Consent is per session and is never remembered.

### AiConsentRevoked (112; either direction)

No payload (empty `data`, exactly). A host revoke is authoritative: the viewer stops using any `AiContext`
immediately. A viewer sends it to withdraw its own request or to end copilot use.

### AiContext (113; host to viewer)

```
[1 scope][4 seq, uint32][2 redactionCount, uint16][4 len, little-endian int32][len bytes UTF-8 redacted text]
```

Sent only while AI consent is active, and only for a scope the host granted. `scope` is `1`
Timeline or `2` ScreenText. `len` is bounds-checked like every other 4-byte length (not negative,
not beyond the buffer) and is at most 65536 bytes. The host records the exact text it sends on its
own timeline. A viewer receiving `AiContext` with no active consent for that scope discards it and records
a Warning. `scope` must be exactly one of `1` or `2` (not `0` or `3`), `len` must not be negative, and
trailing bytes are malformed. `seq` increments per send. `redactionCount` is the host's total replacements,
clamped to 65535. In Phase 6 the host sends only `Timeline` context; `ScreenText` is on the wire but is
never granted.

### AiSummaryOffer (114; viewer to host)

```
[16 id][4 len, little-endian int32][len bytes UTF-8 summary text]
```

New in Phase 6. The viewer offers its own post-session (or mid-session) summary to the host. `len` is not
negative and at most 32768 bytes; the text must be valid UTF-8 and there must be no trailing bytes. AI
consent is **not** required (the text is the viewer's own and the host decides whether to open it), but the
AiCopilot bit, approval and a live connection are. It is sent only on an explicit action by the expert and
the host never displays it automatically.

### Direction and gating of the AI messages

| Type | Sent by | A receiver of the wrong direction |
|---|---|---|
| 110, 114 | viewer | the viewer drops it and records a Warning |
| 111, 113 | host | the host drops it and records a Warning |
| 112 | either | n/a |

All of them are dropped by the host before approval and after disconnect, and ignored unless both Hellos
advertise AiCopilot. A wrong-direction message is malformed: it is dropped, a Warning is recorded, and the
connection stays up.

## Security posture

Every field above is attacker-controlled. The rule applied throughout: **no length-prefixed
read may silently truncate; every declared length is bounds-checked against what actually
remains in the buffer; malformed input throws a typed exception rather than misparsing.**
This applies to `NetworkMessage`, `ScreenDelta`, `StreamFrameMessage`, and
`HelloRejectedMessage` — the four types with a length-prefixed field. `HelloMessage` is
fixed-width and has no such field; a short buffer there throws `EndOfStreamException` from
`BinaryReader` with no additional code required.

## Browser viewer (separate protocol, not versioned)

`WebSocketHostServer.cs` speaks an entirely different, one-way, hand-tagged byte protocol to
the in-browser JS viewer, with no relation to `NetworkMessage`/`Hello`/`StreamFrame`:

| Tag byte | Meaning |
|---|---|
| `0x01` | Full JPEG frame follows |
| `0x02` | Delta + region follows |
| `0x10` | Client ping |

None of the Phase 1 changes above affect this format — no browser JS changes were needed in
any Phase 1 commit.
