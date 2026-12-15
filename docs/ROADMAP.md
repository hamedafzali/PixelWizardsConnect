# PixelWizard Connect Roadmap

This is the one human-readable roadmap. The architecture decisions behind it are in
[ADR-001](ADR-001-architecture.md) (phases 0-5 as originally accepted) and
[ADR-002](ADR-002-ai-collaboration-and-timeline.md) (session timeline, annotations, AI copilot;
supersedes ADR-001's phase table after Phase 4). Where this file and an ADR disagree about phase
numbers after Phase 4, this file and ADR-002 win.

## Product Direction

PixelWizard Connect is a self-hosted, consent-first, attended remote support tool. A person asks
for help, a helper connects, and the person approves explicitly. The helper can see the screen,
optionally control it, and (from Phase 5) draw on it.

What we are building toward, in order:

- self-hosted control over signaling and relay infrastructure, with no third-party cloud
- simple attended support with short-lived connection codes
- clear consent and a local audit trail
- collaboration on the shared screen: vector annotations, freeze-frame, bookmarks, a session timeline
- an opt-in AI session copilot that suggests text and never acts on the remote machine
- later: mobile (camera host and viewer), device inventory, support history

Safety rules that every phase must keep (they are the baseline QA checks):

1. Every session reaches a modal the host explicitly approves. Escape and close both deny. Nothing
   auto-approves. There is no "don't ask again".
2. No media is streamed and no input is accepted before approval. No capture and no encoder start
   before Approve.
3. No unattended access, no silent auto-approval, no backdoor.
4. The viewing badge is always visible while the host is being viewed.
5. AI never executes remote input or actions.

## Phases

| Phase | Content | Status |
|---|---|---|
| 1 | Protocol v2 | Done |
| 2 | Modularize | Done; manual smoke test and consent prompt check pending (not run) |
| 3 | Persistent WebSocket signaling, TURN, coturn | Implemented; exit gate P3.8 pending (not run) |
| 4 | WebRTC transport, H.264, packaging, HTTP routes retired | Implemented; exit gate P4.11 pending (not run) |
| 4-close | Run the Phase 2 check, P3.8 and P4.11; router redeploy; FFmpeg release decision; fix fallout; `/signal` Origin allow-list; host TLS handshake timeout; "Trust new certificate" pins the shown fingerprint | Partly done. The code items (`/signal` Origin allow-list, host TLS handshake timeout, pinning the shown fingerprint) are implemented; the Phase 2 check, P3.8 and P4.11 are pending (not run), and the router redeploy and FFmpeg release decision are open |
| 5 | Browser expert viewer and collaboration core: session timeline, vector annotations, freeze-frame, bookmarks (desktop screen share first) | Implemented, with automated tests and a headless-browser smoke; manual two-machine check pending (not run) |
| 6 | Opt-in AI session copilot | Implemented (desktop and browser viewer), with automated tests; manual check against a real model endpoint pending (not run) |
| 7 | Role-tailored UX (Calm Helper / Pro Workbench), network and codec adaptation, accessibility, signing/notarization, field polish | Partly implemented: adaptive quality, reconnect, role surfaces, opt-in timeline history, macOS capture exclusion. Stage 2-4 manual and device checks pending (not run). Signing/notarization not done |
| 8 | Flutter mobile (camera host and viewer), reusing the Phase 5 annotation/timeline protocol unchanged | Implemented in `mobile/pixelwizard_flutter` and covered by automated tests; **no real-device check has been run (pending, not run)**. The flutter_webrtc adapters compile but have never run (was ADR-001 Phase 6) |

Nothing in phases 2 to 8 counts as passed until its manual check or gate has actually been run
and recorded. "Implemented" means the code and automated tests exist, not that the gate passed.
Later phases were built on top of the unrun Phase 2-4 gates; that is a known risk, not a waiver.

### Phase 4-close

Originally blocked Phase 5 feature work; Phase 5 to 8 code was written anyway. Steps 7 to 9 are
implemented (automated tests only). Steps 1 to 3 are manual gates and are **pending (not run)**;
steps 4 to 6 are open. In order:

1. Run the Phase 2 manual smoke test and consent prompt check.
2. Run the P3.8 gate ([PHASE3-GATE.md](PHASE3-GATE.md)).
3. Run the P4.11 gate (two machines, two carriers; defined in [PHASE4-PLAN.md](PHASE4-PLAN.md), D8).
4. Redeploy the router.
5. Decide how FFmpeg is released (shipped binaries, licensing).
6. Fix whatever steps 1-3 turn up.
7. Add an Origin allow-list to `/signal`.
8. Add a host-side TLS handshake timeout.
9. Make "Trust new certificate" pin the fingerprint that was shown to the user.

Open items from earlier phases are tracked in [BACKLOG.md](BACKLOG.md).

### Phase 5: browser expert viewer and collaboration core

Exit: an expert draws on a live desktop session from a browser, and a bookmark appears on both
peers' timelines.

Status: implemented and covered by automated tests (browser viewer module tests, a Playwright smoke
against the real router in CI, host overlay and protocol tests). Not verified manually: a real
two-machine session (pending, not run). The router serves the viewer at `/viewer/` with a strict CSP.

- Browser expert viewer over WebRTC (ADR-001 Phase 5).
- Session timeline: append-only, per-peer, local JSON Lines. It replaces the `Debug.WriteLine`-only
  `HandlerError` reporting and is also the audit log (ADR-002 B1).
- Vector annotations against a `FrameRef`, never burned into video; optional `Pose` on the wire;
  host-side overlay anti-scam rules (ADR-002 B3).
- Freeze-frame (shared, same `FrameRef` on both peers) and bookmarks.
- Protocol: Hello `Features` byte and messages 90, 91, 100, 101 ([PROTOCOL.md](PROTOCOL.md)). 101 (`TimelineMarker`) landed with Phase 6.
- Calm Helper basics that the Phase 5 UI needs may be pulled forward from Phase 7.

### Phase 6: opt-in AI session copilot

Status: implemented in the desktop client and the browser viewer (separate host AI consent, host-side
redaction, `OpenAI`-compatible provider, text-only output, an architecture scan that keeps the AI
layer away from input and clipboard), with automated tests. Not verified manually against a real
model endpoint (pending, not run). The browser viewer only calls origins the operator lists in
`PW_VIEWER_AI_ORIGINS`.

Exit: with host AI consent, a session produces redacted suggestions during the session and a
redacted summary after it. With consent declined or revoked, nothing is sent to any model and the
session is otherwise unchanged.

- Off by default. Separate host AI consent, never bundled with screen-share consent, per session,
  revocable at any time.
- Redaction on the host before anything leaves the host process. The host timeline records exactly
  what was sent.
- Pluggable `IAiProvider` (local model or cloud API); the consent prompt names the provider kind.
- Text output only. An architecture test enforces that the AI layer cannot reach input injection or
  clipboard sync (ADR-002 B5).
- Protocol: messages 110-114.

### Phase 7: role-tailored UX, adaptation, field polish

- Calm Helper (the person being helped) and Pro Workbench (the expert) as separate interfaces by
  role. See [DESIGN-SYSTEM.md](DESIGN-SYSTEM.md).
- Network and codec adaptation: bitrate/resolution ladder, reconnect on network change, poor-network
  behaviour.
- Accessibility, code signing and notarization, field polish.

Status, by stage:

- **Implemented, automated tests:** adaptive quality ladder and link telemetry (P7.1); 30 s
  rejoin and rebuild after a network change, with fresh host approval every time (P7.2); role
  surfaces, link indicator, plain failure panels (P7.3); opt-in saved history and a safe Clear
  (P7.4); macOS ScreenCaptureKit capture that excludes the overlay and badge and withholds frames
  if exclusion cannot be resolved (P7.5).
- **Pending (not run):** the Stage 2-4 manual and device checks, including real network-change
  recovery, a real impaired link, ScreenCaptureKit on a Mac with the permission flow, and
  screen-reader and contrast checks on the desktop UI.
- **Not done:** code signing and notarization (see [BACKLOG.md](BACKLOG.md)). Linux has no capture
  exclusion work in this phase.

### Phase 8: Flutter mobile

Reuses the Phase 5 annotation and timeline protocol unchanged. World-anchored annotation stays a
future, additive change (ADR-001, annotation model). UI spec: [DESIGN-SYSTEM.md](DESIGN-SYSTEM.md) 6c.

Implemented in `mobile/pixelwizard_flutter` and covered by automated tests (CI runs
`flutter analyze --fatal-infos`, `flutter test` and a generated-tokens check):

- Pure-Dart protocol v2 codecs, golden vectors and 16 KiB data-channel chunking with a capped
  reassembler; `/signal` client with resume and rejoin.
- Fail-closed consent gate: 60 s timeout, Deny is the default, no "remember".
- Host and viewer session cores. Field Camera host is **ShareOnly**: camera, torch, zoom, freeze,
  viewing badge, Stop sharing, pause when backgrounded. The annotation overlay is never put into
  the stream. The phone accepts no remote input and AI is never offered on mobile.
- Mobile Expert Viewer: 6-character code, P/A/R/E/T/L tools, 6-colour palette, freeze and a bookmark
  (`TimelineMarker` 101). It sends no remote input.
- flutter_webrtc adapters with an H.264 `42e01f` preference.

**Pending (not run), every real-device check:** camera, torch and zoom; H.264 interop with the
desktop and browser viewers; TURN on cellular; real router pairing; TalkBack and VoiceOver; dynamic
type; backgrounding. The flutter_webrtc adapters compile but have never been run on iOS or Android.

## Competitor Notes

TeamViewer and AnyDesk set the user expectation for fast remote control, file transfer, unattended
access, address books, permission profiles, and enterprise security controls. TeamViewer is also
moving AI into support workflows with session summaries, recommendations, and an in-session
assistant. AnyDesk emphasizes file transfer, unattended access, two-factor authentication,
permission profiles, and cross-platform use. We follow their conventions for pairing, consent, the
viewing badge and stop/disconnect, and we deliberately do not copy unattended access.

RustDesk is the closest strategic comparison because it is open source, self-hostable, and supports
self-hosted rendezvous/relay servers. That validates the self-hosted server direction. It also shows
the hard parts: NAT traversal, relay fallback, encryption, setup simplicity, and clear documentation.

Microsoft Remote Help is more enterprise-governance focused. It is a useful security model
reference: organization login, role-based access, compliance warnings, and strong consent. It is
tied to Microsoft tenant licensing, so it is less useful as a product model for self-hosted use.

MeshCentral is a reference for a longer-term admin console: web dashboard, agents, remote desktop,
terminal, file transfer, scripting, inventory, and device management.

Sources:

- TeamViewer AI: https://www.teamviewer.com/apac/products/remote/features/ai/
- TeamViewer Session Insights: https://www.teamviewer.com/en-in/global/support/knowledge-base/teamviewer-remote/remote-control/generate-session-summaries-with-session-insights/
- AnyDesk features: https://anydesk.com/en/features
- AnyDesk access docs: https://support.anydesk.com/docs/access
- RustDesk: https://rustdesk.com/
- RustDesk docs: https://rustdesk.com/docs/en/
- Microsoft Intune Remote Help: https://learn.microsoft.com/en-us/intune/intune-service/fundamentals/remote-help-windows
- MeshCentral docs: https://docs.meshcentral.com/meshcentral/

## AI: what to avoid

- AI taking remote control, with or without confirmation (ADR-002 chooses "never")
- always-on screen recording
- sending screenshots or raw pixels to any model (a later scope would need its own consent and ADR)
- sending anything to a cloud model by default
- a vague chatbot UI without session context

## Features competitors teach us to consider (not scheduled)

- Remote support: file transfer, clipboard sync, multi-monitor, session recording with consent,
  speed-versus-quality controls.
- Admin and team: device list, roles and permissions, connection history, support notes, branding.
- Security: end-to-end session encryption, brute-force protection, block/allow lists, 2FA for any
  admin console.

Unattended access is excluded by safety rule 3, not just unscheduled.
