# PixelWizard Connect — Signaling Protocol (v1)

**Status: accepted (P3.2).** The router implements it from P3.3.

This is the reference for the router's WebSocket endpoint, `/signal`. Two WebRTC peers use it to
find each other and exchange SDP and ICE candidates. It is meant to be complete enough to
implement a client from without reading the Go.

The endpoint does not carry a session. Media and input travel over WebRTC once ICE connects; the
router never sees them. The HTTP `/register` and `/connect` routes this endpoint replaced were removed in Phase 4
(P4.10); the router now serves `/signal`, `/health` and, from Phase 5, the static browser viewer
under `/viewer/` (see *Browser viewer* below).

## Transport

- A WebSocket at `/signal`. Deployed behind Caddy as `wss://`; the router itself listens in plain
  text, and the IP it uses for limits comes from `TRUSTED_PROXY_CIDRS`, as it does for the HTTP
  routes.
- Every message is one **text** frame holding one JSON object. Binary frames are an error
  (`bad-message`).
- Keepalive uses WebSocket ping control frames, not JSON. The router pings every 20 s and closes
  the socket if no pong arrives within 10 s. Clients do not need to ping.

### Envelope

```json
{ "v": 1, "type": "join", "code": "K7Q2MX" }
```

| Field | Rule |
|---|---|
| `v` | Required integer. The router supports exactly `1`. A missing or non-integer `v` is `bad-message`; any other integer is `unsupported-version`. |
| `type` | Required string. |
| others | Per type, below. Unknown fields are ignored. |

### Unknown message types

A well-formed envelope with a `type` this build does not recognise is **ignored**: not relayed,
not answered, and the socket stays open. This is the same rule as the Phase 1 binary envelope,
for the same reason: a newer peer can add a type without every peer updating at once.

| Situation | Outcome |
|---|---|
| Not JSON, not an object, binary frame, missing or bad `v` or `type` | `error bad-message`, close |
| `v` is an integer other than 1 | `error unsupported-version`, close |
| Frame larger than 64 KiB | `error too-large`, close |
| Known `type`, wrong fields, or sent at the wrong point in the sequence | `error bad-message`, close |
| Unknown `type`, otherwise well-formed | Ignored, socket stays open |

## Sequence

```
host                         router                        viewer
  |--- register ------------->|                               |
  |<-- registered {code} -----|                               |
  |                           |<------------- join {code} ----|
  |<-- peer-joined {turn} ----|---- joined {turn} ----------->|
  |--- offer ---------------->|---- offer ------------------->|
  |<-- answer ----------------|<--- answer -------------------|
  |--- candidate ... -------->|---- candidate ... ----------->|   (both directions,
  |<-- candidate ... ---------|<--- candidate ... ------------|    as gathered)
  |--- end-of-candidates ---->|---- end-of-candidates ------->|
  |<-- end-of-candidates -----|<--- end-of-candidates --------|
  |--- bye ------------------>|---- bye --------------------->|   (either side)
```

- **The host offers.** It is the side that will add media tracks in Phase 4.
- **Candidates are trickled.** A peer sends each candidate the moment `onicecandidate` fires
  and sends `end-of-candidates` only when gathering completes. This is required: SIPSorcery
  leaves relay candidates out of `localDescription.sdp` (ADR-001, gate findings). Peers must not
  wait a fixed delay and must not splice candidates into the SDP.
- **Pairing is not consent.** `peer-joined` means a viewer has the code. The host app still
  shows its approval modal before any session starts, exactly as on the TCP path; nothing on this
  channel can approve a session.

## Messages

### Pairing (to and from the router)

| `type` | Direction | Fields | Notes |
|---|---|---|---|
| `register` | host → router | none | First message on a host socket. |
| `registered` | router → host | `code`, `resumeToken` | `code` is 6 characters from the router's code alphabet (no 0/O or 1/I), unique among open registrations, one-time use, valid for the code TTL (30 min). |
| `resume` | host → router | `resumeToken` | First message on a new host socket, instead of `register`. See *Reconnecting*. |
| `resumed` | router → host | `code` | Same code as before. |
| `join` | viewer → router | `code` | First message on a viewer socket. |
| `joined` | router → viewer | `turn` (optional), `rejoinToken` | The room is now paired. `rejoinToken` is this side's mid-session token (see *Reconnecting mid-session*). |
| `peer-joined` | router → host | `turn` (optional), `rejoinToken` | Sent at the same moment as `joined`. |
| `peer-left` | router → peer | none | The other socket closed or sent `bye`. The router then closes this socket. |
| `error` | router → peer | `code`, `message` | Always followed by close. `message` is for logs, not for users. |

TURN credentials are issued at **pairing** time, not at registration, so a host that waited
29 minutes for a viewer still gets credentials with a full lifetime.

```json
"turn": {
  "urls": ["turn:turn.example.org:3478?transport=udp",
           "turns:turn.example.org:443?transport=tcp"],
  "username": "1767225600:9f3c1a7e2b",
  "credential": "q8m4Zx1...="
}
```

`username` is `<expiry, unix seconds>:<random id>` and `credential` is
base64(HMAC-SHA1(secret, username)), coturn's `use-auth-secret` scheme. Each side gets its own
pair. `turn` is omitted when the router has no TURN secret configured; peers then have STUN and
host candidates only. There is no static-credential fallback.

### Relayed between the paired peers

The router checks that the room is paired, the fields are present and are strings or numbers as
listed, and the frame is within limits. It never reads or changes the content, and it forwards
the frame unaltered.

| `type` | Fields |
|---|---|
| `offer` | `sdp` |
| `answer` | `sdp` |
| `candidate` | `candidate`, `sdpMid` (string or null), `sdpMLineIndex` (integer or null) |
| `end-of-candidates` | none |
| `bye` | `reason` (optional string, for logs) |

Messages from one peer are delivered to the other in the order they were sent. Any relayed type
sent before pairing is `bad-message`.

### Error codes

| `code` | When |
|---|---|
| `bad-message` | See the table under *Unknown message types* |
| `unsupported-version` | `v` is not 1 |
| `too-large` | Frame over 64 KiB |
| `code-unknown` | `join` with a code that does not exist or has expired |
| `code-used` | `join` with a code that has already been joined |
| `resume-rejected` | `resume` with an unknown or expired token |
| `rejoin-rejected` | `rejoin` with an unknown, spent or expired token, or after the rejoin window |
| `rate-limited` | Any limit below |
| `timeout` | No first message within 10 s of connecting |

## Reconnecting

v1 covers one case only: **a host waiting for a viewer** loses its socket (laptop sleeps, Wi-Fi
changes).

- When a registered, unpaired host socket closes, the router keeps the registration for 60 s.
- A new socket sending `resume {resumeToken}` within that time gets `resumed {code}`, with the
  same code, and the host keeps waiting.
- After 60 s the registration is deleted and its code becomes `code-unknown`.

### Reconnecting mid-session (Phase 7, additive)

Once paired, a socket that **drops without a WebSocket close frame** (a network change, a dead
link; also a missed pong) no longer ends the room at once. The router keeps the room for at most
**30 s** (`SIGNAL_REJOIN_WINDOW`; `0` turns this off) so the peer can come back and the two apps
can run an ICE restart on the same peer connection. Everything else still ends the room
immediately, as before: a close frame (a normal close or going away), a `bye`, and any protocol
error. A peer that ends the session on purpose therefore closes the socket properly or sends `bye`.

| `type` | Direction | Fields | Notes |
|---|---|---|---|
| `rejoin` | peer → router | `rejoinToken` | First message on a new socket, instead of `register`/`resume`/`join`. |
| `rejoined` | router → peer | `rejoinToken`, `peerPresent`, `turn` (optional) | The socket now holds this side of the same room. `rejoinToken` is the **new** token; the old one is spent. `peerPresent` is `true` when the other side is attached right now (no `peer-rejoined` will follow) and `false` when it is still between sockets (wait for `peer-rejoined`). `turn` is a fresh credential pair. |
| `peer-dropped` | router → peer | none | The other side's socket dropped; the room is waiting for it. The socket stays open. |
| `peer-rejoined` | router → peer | none | The other side is back on a new socket. |

- At pairing each side gets its own `rejoinToken` (32 random bytes, hex), in `joined` (viewer) and
  `peer-joined` (host). It is valid for that room and that side only. The router compares it in
  constant time, and replaces it on every use (single use per drop).
- `rejoin` shares the per-IP limiter of `register` and `resume`.
- A `rejoin` within the window reattaches the new socket to the **same room and side**. It never
  creates a room, never returns a code and never pairs anyone else. If the old socket of that side
  is still open but half-dead, the new one replaces it.
- The peers do **not** restart ICE (the stack cannot rotate ICE credentials). After `rejoined`,
  and `peer-rejoined` when `peerPresent` was `false`, each peer builds a **new** peer connection
  and runs the usual offer/answer over the rejoined socket (the host offers). A new peer
  connection is a new transport: the host must approve it again. Candidates trickle as before. Relayed
  messages sent while the other side is between sockets are dropped, not queued.
- When the window runs out the room is deleted, the remaining peer gets `peer-left`, the socket
  closes, and the code is `code-unknown`. Reconnecting after that needs a new code and a new
  approval. A `rejoin` with an unknown, spent or late token is answered with `rejoin-rejected`.
- Rejoin is only about signalling. Whether a session may continue is decided by the peers (docs/PHASE7-PLAN.md, P7.2).

`resumeToken` is 32 random bytes, hex-encoded, compared in constant time, and valid only for the
registration it was issued with.

## Limits

| Limit | Value |
|---|---|
| Frame size | 64 KiB (an SDP offer with one data channel is about 1–3 KiB) |
| Messages per socket | 100 per 10 s, then `rate-limited` |
| Open sockets per IP | 20 (offices share one public IP) |
| `register`, `resume` and `rejoin` | One per-IP limiter, shared by the three (10 per minute) |
| `join` | Its own per-IP limiter (10 per minute) |
| First message | Within 10 s of the upgrade |
| Unpaired registration | Code TTL (30 min), plus the 60 s resume window after a socket drop |
| Paired room, one side dropped | 30 s rejoin window, then the room is deleted |

All of these are environment-configurable like the existing ones, and the defaults above are
what tests assert.

## Security posture

- **The code is the capability**, as it is today. Six characters from a 32-character alphabet
  (A–Z and 2–9, without the lookalikes 0/O and 1/I) is about 1 × 10⁹ codes; the per-IP join
  limit and one-time use are what make guessing impractical.
- **The router is trusted with the SDP.** It could replace the DTLS fingerprint and sit in the
  middle. That is the same trust it already has over `sessionSecret` on the HTTP route, and it is
  why the router is self-hosted. End-to-end fingerprint verification (for example, a short code
  both users compare) is not in v1.
- **The router never logs** SDP, candidates, TURN credentials, resume tokens or rejoin tokens. It logs codes
  only when they are created and expired, as it does now.
- **`Origin` is checked against an allow-list.** `SIGNAL_ALLOWED_ORIGINS` (comma-separated exact
  origins, default empty) lists the browser origins that may open `/signal`. A request with no
  `Origin` header is allowed, because native clients send none; a request with one must match an
  entry (scheme and host case-insensitive, default ports 443/80 ignored) or the router answers
  `403` before the upgrade. `Origin: null` is always rejected. Rejected requests create no peer
  and do not count against the per-IP socket limit. This is a browser CSRF/cross-site control,
  not authentication: a non-browser client can omit or forge the header. An invalid list entry
  stops the router at startup.
- **Every field is attacker-controlled.** The router validates types and sizes before acting
  and closes on anything it does not expect, apart from unknown `type`.

## Browser viewer

From Phase 5 the router also serves the browser expert viewer ("Pro Workbench") as static files
under `/viewer/` (`/viewer` redirects to `/viewer/`), embedded in the binary. The page opens
`/signal` on its own origin (`wss://` when the page is `https://`) and is the **joiner**: it sends
`join`, receives `joined` and the host's `offer`, answers, and trickles candidates, exactly like the
.NET viewer. It accepts the host's `control` and `media-jpeg` data channels (and an H.264 video
track when offered).

Because a browser always sends `Origin`, **operators must add the router's public origin to
`SIGNAL_ALLOWED_ORIGINS`**, for example `SIGNAL_ALLOWED_ORIGINS=https://router.example.org`.
Without it the upgrade is refused with `403` and the viewer reports that it cannot reach the
router. Native clients are unaffected. The viewer pages carry a strict Content-Security-Policy
(own-origin scripts and styles only, no framing) and `Referrer-Policy: no-referrer`.

## Test vectors

Example messages, one file per type, live in `router-server/testdata/signaling/`. The Go tests
and the .NET `SignalingClient` tests (P3.6) both read them. Each side must parse every file, and
re-serializing it must produce the same JSON value. That shared test is the contract between the
two languages.
