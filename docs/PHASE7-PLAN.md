# Phase 7 plan: role-tailored UX, adaptation, field polish

Scope from [ROADMAP.md](ROADMAP.md) Phase 7. Flutter mobile (Phase 8) is out of scope.
Safety rules from ADR-001, ADR-002 and DESIGN-SYSTEM §7 are unchanged; nothing in this phase may
start media, accept input or carry AI context before the existing approvals.

## P7.1 Adaptive quality

`PixelWizard.Core.Media.QualityLadder` is the state machine (pure, tested on its own). The host feeds
it one `LinkSample` per second while media is approved and the link is up:

- RTT and loss: RTCP receiver reports for the H.264 track; RTT from Ping/Pong when there is no RTCP.
- Backpressure: the media send queue stayed above its high-water mark during the interval.

Each `QualityDecision` with a change re-configures the host pipeline: H.264 target bitrate (base
bitrate × factor), frame rate, resolution scale; the bottom rung of the default ladder switches the
session from the H.264 track to media-jpeg StreamFrames without ending the session. Leaving
media-jpeg for H.264 again happens only by walking back up the ladder. Every change is a timeline
event (kind, old rung, new rung, reason). The ladder cannot start, stop or pause a session.

`LinkQualitySnapshot` is what the Pro Workbench indicator shows. It is display-only.

## P7.2 Reconnect safety rules (Lead-owned)

The existing rule stays: a **new** transport connection always starts unapproved
(`HostSession` resets approval on `Connected`), so any reconnect that creates a new transport needs a
fresh host approval through `ConsentGate`.

Mid-session recovery (network change) is allowed only under all of these:

1. **Same room, same peer, fresh approval.** SIPSorcery 10.0.16 has no real ICE restart
   (`restartIce()` keeps the ICE credentials and does not re-run checks), so recovery re-pairs
   through the router's rejoin token and builds a **new** peer connection. That is a new transport,
   so the host must approve again through `ConsentGate` before any media or input; approval is
   never remembered or carried over. The consent dialog may say the helper reconnected after a
   network change; the Allow flow is unchanged.
2. **Nothing flows while the link is down.** Media capture and encoding pause, input from the viewer
   is not accepted, and no collaboration or AI messages are sent until the link is back.
3. **Bounded.** The recovery window is at most 30 s. When it expires the session ends; reconnecting
   after that needs a new code and a new approval.
4. **The host stays in control.** During recovery the viewing badge stays visible with
   "Reconnecting…", and **Stop sharing** works and ends the session at once.
5. **AI consent does not survive a link loss.** It ends when the link drops; the expert must ask
   again and the host must allow again.
6. **Signalling for recovery** (router changes) uses a room-scoped rejoin token issued at pairing,
   compared in constant time, rate-limited, valid only for that room and only inside the window.
   It never yields a new code and never pairs a different peer.
7. **Audited.** Link lost, recovery started, recovered and recovery failed are timeline events on
   both peers.

## P7.3 Role interfaces

Role is chosen by what the person is doing (hosting = Calm Helper, viewing = Pro Workbench), never
by a toggle or a preference (DESIGN-SYSTEM §6a).

## P7.4 Timeline persistence

Off by default. When the user turns it on in settings, each session is written as one JSON Lines
file under the app's own timeline folder (`JsonLinesTimelineStore`, redacted). **Clear timeline
history** deletes only regular files matching the store's own file pattern inside that folder; it
never follows links and never deletes anything outside it. This overrides ADR-002's earlier default
of "keep locally".

## P7.5 macOS capture exclusion

macOS capture moves to ScreenCaptureKit with the host overlay and the viewing badge excluded from
the captured content (so annotations are never burned into the stream). The current
`CGDisplayCreateImage` path remains a fallback only where ScreenCaptureKit is unavailable, and the
fallback is logged.
