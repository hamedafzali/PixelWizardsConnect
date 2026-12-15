# ADR-002: Session timeline, collaboration tools and an opt-in AI copilot

- **Status**: Accepted. Phases 5 and 6 are **implemented and covered by automated tests**; no manual
  check has been run. Per `docs/ROADMAP.md`, "implemented" means the code and automated tests
  exist, not that a gate passed.
  - Implemented: the append-only per-peer JSON Lines session timeline, which is also the audit log
    (`PixelWizard.Core/Timeline`); vector annotations against a `FrameRef`, never burned into video,
    with the host overlay anti-scam rules; freeze-frame, bookmarks and `TimelineMarker` (101); the
    opt-in AI copilot (messages 110-114) with separate per-session host AI consent, host-side
    redaction, text-only output, and an architecture test (`AiBoundaryTests`) that keeps the AI layer
    away from input injection and the clipboard.
  - The browser viewer (`router-server/viewer`) and the Flutter mobile client
    (`mobile/pixelwizard_flutter`) reuse these messages. The mobile client never offers AI; its host
    drops types 110-114.
  - Not implemented: the `ScreenText` AI scope (it stays on the wire but is never granted) and
    sending raw pixels or screenshots to a model (see the Phase 6 addendum).
  - **Pending (not run):** the Phase 5 manual two-machine check; the Phase 6 check against a real
    model endpoint; the Phase 8 real-device checks; and runbook sessions S1-S4 in
    [MANUAL-RUNBOOK.md](MANUAL-RUNBOOK.md).
- **Date**: 2026-12-10
- **Author**: solo maintainer
- **Extends**: `docs/ADR-001-architecture.md` (annotation model, consent-first stance)
- **Supersedes**: the phase table in ADR-001 *after Phase 4*. Phases 0-4 and the decisions in
  ADR-001 stand. The new numbering is in `docs/ROADMAP.md`.

---

## Context

Phases 1-4 delivered the protocol, the modular client, signaling/TURN and a WebRTC transport with
H.264. Two gaps and one opportunity follow from that:

- **No record of what happened in a session.** Handler failures are reported through
  `ISessionTransport.HandlerError`, and the current subscribers only write to `Debug.WriteLine`.
  There is no audit trail of consent decisions, approvals, input grants or transport fallbacks.
- **Collaboration is one-way.** The expert sees the screen and can control it, but cannot point at
  something, pause on a moment, or mark it for later. ADR-001 already decided annotations are
  screen-space vector primitives with an optional `Pose`; it did not specify the wire format, the
  host-side risks, or how annotations relate to the audit trail.
- **AI can help, and is the highest-risk feature we could add.** Competitors ship session
  summaries and in-session assistants. In a product whose entire value is that the host stays in
  control, an AI that sees the screen or acts on it must be designed around that, not bolted on.

### Goals

1. One append-only session timeline per peer that also serves as the audit log.
2. A way to refer to an exact frame from annotations, freeze-frame and bookmarks.
3. Annotations, freeze-frame and bookmarks that cannot be used to trick the host.
4. An optional AI copilot where the host decides what leaves their machine, and AI cannot act.
5. No change to the existing safety rules (below), and no protocol version bump.

### Safety rules that must survive

These are checked by QA in every phase and are restated here because this ADR adds new ways to
break them.

1. Every session reaches a modal the host explicitly approves. Escape and close both deny.
   Nothing auto-approves. There is no "don't ask again".
2. No media is streamed and no input is accepted before approval (no capture and no encoder
   before Approve).
3. No unattended access, no silent auto-approval, no backdoor.
4. The viewing badge is always visible while the host is being viewed.
5. AI never executes remote input or actions.

Consent UI friction is a feature and is unchanged.

---

## Decision

**Add a per-peer append-only session timeline; reference frames through `FrameRef`; build
annotations, freeze-frame and bookmarks on those two; add an opt-in AI copilot with local-first
pluggable providers, host-side redaction and a separate host consent; and make it structurally
impossible for AI output to become input.**

### B1. Session timeline

`ISessionTimeline` will live in `PixelWizard.Core` and is added in Phase 5. It does not exist yet.

- **Append-only, per peer.** Each peer keeps its own timeline. There is no edit or delete API.
  Retention is a local setting; the default is to keep locally and upload nothing anywhere.
  (Phase 7 changed this: persistence is off by default until the user enables it, see
  PHASE7-PLAN P7.4.)
- **Event fields:**

| Field | Meaning |
|---|---|
| `Seq` | Monotonic per session per peer |
| `UtcTime` | Wall-clock time of the event |
| `MonotonicOffset` | Time since session start (immune to clock changes) |
| `Source` | `Host`, `Viewer`, `System`, `Ai` |
| `Kind` | See below |
| `Severity` | `Info`, `Warning`, `Error` |
| `Sensitivity` | `Public`, `Personal`, `Secret`; drives redaction (B4) |
| typed fields | Per-`Kind` payload |
| `FrameRef` | Optional, see B2 |

- **Initial kinds:**
  - session lifecycle: connected, hello, approved, denied, disconnected
  - consent decisions: screen share and AI, each recording who decided and when
  - transport: selected candidate pair, codec, fallback to JPEG, keyframe requests
  - errors: handler errors and transport errors
  - input control granted and revoked
  - annotation, freeze/unfreeze, bookmark add/edit/remove
  - AI invocation (B4)
  - chat (content is `Personal`)
- **Replaces `Debug.WriteLine`-only error reporting.** Handler and transport errors become
  timeline events with `Severity = Error`, so they survive the process and are visible to the user.
- **Persistence:** one JSON Lines file per session, stored locally.
- **The audit log is the timeline filtered to security-relevant kinds.** There is no second store
  to keep in sync.
- **Not synced wholesale.** Only events that are themselves wire messages (bookmarks, annotations,
  freeze, AI consent) exist on both sides, because each peer logs what it sent and received. A
  peer's errors, transport details and AI invocations stay on that peer.

### B2. FrameRef

Anything that points at a frame uses a 6-byte `FrameRef`:

```
[1 byte StreamId][1 byte RefKind][4 bytes uint32 Value, little-endian]
```

| RefKind | Value | Used by |
|---|---|---|
| 1 | `StreamFrame` `SequenceNumber` | JPEG / `media-jpeg` path |
| 2 | RTP timestamp (90 kHz) of the H.264 access unit | H.264 track. The host sets it and the viewer receives it, so both peers know it |

ADR-001 calls this identifier `FrameId`; `FrameRef` is the name used from here on.

The host keeps a small ring buffer of recent frames indexed by `FrameRef`, so freeze-frame and
annotations can show the same pixels the viewer saw. If a frame has aged out of the buffer, the
host shows the annotations over the live screen and displays a notice that the frame is no longer
available.

### B3. Annotations, freeze-frame, bookmarks

**Annotations** are vector primitives against a `FrameRef`. They are never rasterized into the
video (ADR-001 constraint 3, kept). `IAnchorResolver` has one implementation, `ScreenSpaceResolver`,
and the wire format carries an optional `Pose` from day one (ADR-001 constraints 1 and 2, kept).

- Coordinates are `float32`, normalized 0..1 of the referenced frame, so they are independent of
  resolution.
- Shapes: freehand stroke, arrow, rectangle, ellipse, text label (max 120 characters), laser
  pointer. The laser pointer is ephemeral: it is never stored and appears on the timeline only as
  start and stop.
- Operations: add, update, remove, clear-all. Each annotation has a 16-byte id and an author role.
- **Who may change what.** The receiving peer takes the author from the session role of the peer
  that sent the op, not from the `authorRole` byte; an `authorRole` that does not match the
  sender's session role is malformed. Update and remove apply only to the sender's own
  annotations, except that the **host may remove any annotation** (it is the host's screen).
  Clear-all removes every annotation regardless of author, and either peer may send it. The same
  ownership rule applies to bookmark update and remove, without the host exception.
- The laser shape is always ephemeral; the `ephemeral` flag is reserved for future shapes and is
  ignored on the others in this revision.

**Host-side overlay rules.** Annotations are drawn on the host's real screen. A remote party could
use that to draw a fake dialog or a fake "click here" label, which is a scam vector. The host
overlay therefore:

- is visibly framed or tinted as "drawn by the remote helper";
- never covers or obscures the viewing badge or any consent UI;
- cannot render system-looking chrome: no images, no arbitrary fonts, and text labels use one
  fixed annotation style;
- is click-through: it never captures or generates input;
- can be hidden or cleared entirely by the host in one action, at any time.

Annotations are dropped by the host before approval and after stop or revoke, exactly like input.
This is also why they travel on the Control plane and are rejected in the same early-drop path.

**Freeze-frame.** Either side can request it. A shared freeze shows the same `FrameRef` on both
peers. Video keeps flowing underneath so unfreezing is instant. A local-only freeze (the viewer
pauses its own view) needs no protocol.

**Bookmarks** carry an id, `FrameRef`, created-by role, UTC time, a label (max 80 characters), a
note (max 2000 characters, `Personal`) and optional tags. Add, update and remove are mirrored over
the wire. Tags are local-only in this revision; the `BookmarkOp` layout has no tag field. Thumbnails are rendered locally by each peer from its own frame buffer and are never
sent.

### B4. AI copilot data flow (Phase 6)

- **Off by default, two consents.** The expert enables the copilot on their side. The host grants
  AI consent in a separate step that is distinct from, and never bundled with, screen-share
  consent. The host can revoke at any time and revocation takes effect immediately. The viewer
  can also withdraw its own request or end copilot use; either side's revoke ends AI for the session
  until a new request and a new host consent. Consent is per
  session: it is never remembered and there is no "always allow".
- **Scopes the host chooses:**
  - `Timeline`: redacted session events only.
  - `ScreenText`: on-screen text extracted on the host and redacted on the host.
  - Raw pixels and screenshots are **not** sent to any model in Phase 6. Adding them later needs
    its own scope, its own consent and its own ADR.
- **Redaction runs on the host, before data leaves the host process.** It uses the event
  `Sensitivity` plus pattern redaction: email addresses, phone numbers, IP addresses, card- and
  IBAN-like numbers, secrets and tokens, and file paths under user profiles. The host records
  exactly what it sent (the redacted text) on its own timeline, so the host can audit what left.
- **Flow:**
  1. The host assembles redacted context.
  2. After AI consent, it sends the context to the viewer over the `control` channel only.
  3. The viewer's copilot calls the provider the expert configured.
- **Pluggable provider.** `IAiProvider` is an interface in `PixelWizard.Core`. An implementation
  may be a local model or a cloud API. The consent prompt names the provider kind (local, or cloud
  plus host name) so the host knows where text goes. Changing provider mid-session requires new
  host consent.
- **Per-call audit.** Every model invocation is logged on the viewer timeline as `AiInvocation`:
  provider, scope, bytes sent, redaction counts, latency, outcome. The host's timeline holds what
  the host sent.
- **Outputs:** next-step suggestions (text) during the session, and a redacted post-session
  summary after it. The summary is generated on the viewer, shown to the expert and saved locally.
  It is offered to the host as text, and the host may decline. Whether a copy goes to the host by
  default is an open question (below).

### B5. AI never produces input

This is a structural rule, not a setting.

- AI output types carry text only: suggestion text, rationale, and optional command text for a
  human to read. No type in the AI layer can represent a mouse, keyboard or clipboard action.
- `IInputInjector` is reachable only from `HostSession` handling input messages from an approved
  human viewer. The AI layer has no reference to input message types, `IInputInjector` or
  clipboard sync.
- **Phase 6 must add an architecture test** that fails the build if the AI layer references input
  message types, `IInputInjector` or clipboard sync. It is named here and not written now, because
  there is no AI layer yet.
- There is no "apply suggestion" control that maps to input. Copying suggestion text to the
  expert's own local clipboard is allowed. It is never sent automatically to the host clipboard.
- **Why "never" rather than "with confirmation".** A confirmation prompt on a model's proposed
  action is a consent surface that a tired or rushed human clicks through, and the model's output
  is influenced by untrusted screen content (prompt injection). Never removes that whole class of
  risk. The cost is small: the expert can still read the suggestion and act on it themselves with
  the existing, approved, human-driven input path. Reopening this needs a new ADR.

### B6. Safety rules and where each is enforced

| Rule | New surface in this ADR | Enforcement |
|---|---|---|
| 1. Explicit host approval modal; Escape/close deny; no auto-approve | AI consent is a second, separate modal | AI consent defaults to "Don't allow"; Escape and close deny |
| 2. Nothing streamed or accepted before approval | Annotation, freeze, bookmark and AI messages | All are Control-plane messages dropped before approval |
| 3. No unattended access or backdoor | Timeline and AI add no remote entry point | The copilot runs on the viewer and only inside an approved session |
| 4. Viewing badge always visible | Annotation overlay could cover it | Overlay may never cover the badge or consent UI; badge also shows when AI is on |
| 5. AI never executes remote input | The whole AI layer | B5: text-only types, no reference to input code, architecture test |

---

## Consequences

### Positive

- One mechanism (the timeline) provides error reporting, audit and the data the copilot summarizes.
- `FrameRef` gives annotations, freeze and bookmarks one shared way to name a frame. Annotating
  an H.264 stream does not need the JPEG sequence numbers.
- The host sees and can audit everything that leaves for a model, and can stop it instantly.
- Phase 8 mobile reuses the same messages unchanged.
- No `ProtocolVersion` bump: the new messages are skippable by older peers and capability is
  negotiated by an optional trailing Hello byte (see `PROTOCOL.md`).

### Negative / accepted costs

- The host maintains a frame ring buffer and a redaction pipeline, which is extra memory and a
  component that must be right (regex redaction is best-effort, not a guarantee).
- The host overlay is a new always-on-top surface per platform, with strict rules to maintain.
- Two consent modals lengthen the path to an AI-assisted session. This is intended.
- Timelines are local and unsynced, so a session's two sides can disagree on non-wire events.
- A cloud `IAiProvider` sends redacted text to a third party chosen by the expert. The host is
  told the destination, but cannot inspect the provider's retention.

### Open questions

- Should a copy of the post-session summary go to the host by default, or only on request?
- What is the default timeline retention period (and is "forever, local" acceptable)?
- Which local model or models do we support first for `IAiProvider`?
- Is `Features` best kept as an optional trailing Hello byte, or moved to a dedicated Hello field
  or message later if more than eight flags are needed?
- Should the host see a running list of AI invocations during the session, or only the final log?

---

## Alternatives considered

- **Burn annotations into the video.** Simplest for viewers, but makes world anchoring impossible
  to retrofit (ADR-001) and puts the helper's drawing in the host's capture. Rejected.
- **Sync timelines wholesale between peers.** Gives one shared history but would send each side's
  errors, transport details and AI activity to the other, and needs conflict handling. Rejected;
  only wire-level events are mirrored.
- **A separate audit log next to the timeline.** Two stores that can drift. Rejected.
- **Send screenshots to a vision model.** More capable, but raw pixels carry passwords and
  personal data that pattern redaction cannot reliably remove. Deferred to a separate scope, consent
  and ADR.
- **Redact on the viewer or provider side.** The data has already left the host. Rejected.
- **Bundle AI consent into screen-share consent, or remember it.** Hides a second data
  destination behind a first approval. Rejected.
- **"AI may act with confirmation".** See B5. Rejected in favor of never.
- **Cloud-only AI provider.** Conflicts with the self-hosted, no-third-party stance. Providers are
  pluggable with local first.
- **Bump `ProtocolVersion` to 3.** Would reject every older peer for a purely additive feature.
  The existing skip-unknown rule and an optional Hello byte are enough.

## Revisit triggers

- A request to let AI act on the remote machine, or to send pixels to a model: needs a new ADR.
- More than eight collaboration/AI feature flags are needed.
- World-anchored annotation work starts (uses the reserved `Pose`).
- A concrete overlay abuse is reported against the rules in B3.

## Addendum (Phase 5): viewer hosting

The browser expert viewer is served by the router itself, as static files embedded with `go:embed`
at `/viewer/`, rather than from a separate site or a CDN.

- **Same origin as `/signal`.** The page connects to `/signal` on its own origin, so there is no
  cross-origin setup beyond adding that origin to `SIGNAL_ALLOWED_ORIGINS`, which the router already
  checks for browsers.
- **One deploy.** The viewer ships in the router binary and image; its version always matches the
  signaling protocol the router speaks.
- **Strict CSP.** Because everything is first-party (plain ES modules, no build step, no CDN, no
  inline script or style), the page is served with `default-src 'none'; script-src 'self';
  style-src 'self'; img-src 'self' blob: data:; media-src 'self' blob:; connect-src 'self';
  frame-ancestors 'none'; base-uri 'none'; form-action 'none'`. Peer-provided text (annotation text,
  bookmark labels) is rendered with `textContent` only.
- **View-only in this slice.** The browser viewer does not forward mouse, keyboard, clipboard or chat
  to the host. It can view, annotate, freeze and bookmark, and only when the host advertises the
  matching Hello `Features` bits.

## Addendum (Phase 6): copilot decisions

Recorded when Phase 6 started. These close or narrow the open questions above.

- **Consent state machine.** `PixelWizard.Core.Ai.AiConsent`, the same class on both peers:
  Off → Requested → Granted or Off; any state → Off on revoke or session start/end. One open request
  at a time. A new request while granted (for example another provider) ends the grant first. Every
  exit from Granted cancels a token so in-flight model calls stop at once. Nothing is remembered.
- **Scopes in Phase 6.** Only `Timeline` can be granted. `ScreenText` stays on the wire but is never
  granted, because it needs on-host text extraction that does not exist yet; adding it needs its own
  review. Raw pixels remain out of scope.
- **What the host sends.** Built only from the host's own timeline: `Secret` events are never sent;
  `Personal` events contribute their kind and time only; `Public` events contribute kind, time and
  message. AI events are never fed back. The result then passes the host pattern redactor
  (`PatternAiContextRedactor`), which fails closed. The host logs the exact text it sent.
- **Provider kind.** The viewer classifies its configured endpoint: a loopback host is `Local`;
  anything else, including another machine on the LAN, is `Cloud` and the consent prompt shows its
  host name. The host cannot verify this, so the prompt says "Your helper says…".
- **Summary to the host (closes the first open question).** Never by default. The expert must press
  "Share summary with host", which sends `AiSummaryOffer` (114, viewer to host). The host then sees a
  notice and must choose to open it. 114 is new in the reserved 110-119 range.
- **Shared markers.** `TimelineMarker` (101) is a short text marker either peer adds; both peers log
  it with the same id. Bookmarks keep using `BookmarkOp` (100) and are logged on both peers when applied.
- **Host visibility (closes the last open question).** The host sees the "AI assistant is on" state
  and a running count of context sends during the session; the detailed log is on its timeline.
