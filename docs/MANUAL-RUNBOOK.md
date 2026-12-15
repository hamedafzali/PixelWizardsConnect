# End-to-end readiness and manual verification runbook

**Status: every check below is pending (not run).** Automated coverage (CI on `main`) is listed for
context only; it does not pass any manual gate. A gate passes only when its session is actually run
and the results are recorded in the file named for it, with no personal details (no names, device
names, IPs, phone numbers or real domains; use `example.org` and `203.0.113.x`).

Sessions are ordered by dependency: S1 unblocks S2–S4. Each session is sized to fit one sitting.

| Session | Covers gates | Needs | Time | Record in |
|---|---|---|---|---|
| S1 Router + TURN | P3.8, router redeploy | VPS or forwarded host, DNS, 2 devices on 2 carriers | ~60 min | [PHASE3-GATE.md](PHASE3-GATE.md) |
| S2 Desktop ↔ desktop | Phase 2 smoke + consent, P4.11, Stage 2–4 desktop checks | Mac + Windows PC, 2 carriers | ~90 min | `PHASE4-GATE.md` (new) |
| S3 Browser Pro Workbench + AI | Phase 5 two-machine, Phase 6 real-model | Desktop host + any browser, optional AI server | ~60 min | `PHASE5-6-GATE.md` (new) |
| S4 Mobile | Phase 8 real-device | 1 iPhone, 1 Android phone, desktop host | ~90 min | `PHASE8-GATE.md` (new) |

Record pass/fail per step. A failed step is a result, not a reason to skip the rest: note it and
carry on unless the step blocks everything after it.

## Before any session

- Build from the same `main` commit on every device and note the short SHA in the record.
- Delete `bin/` and `obj/` under `avalonia/PixelWizard.AvaloniaClient` on each desktop after pulling
  (stale builds cause silent exits on Windows; `diagnose-windows.cmd` helps).
- Mac: grant Screen Recording and Accessibility to the app before starting.
- Have a stopwatch and a second person (or a second phone) to act as the helper.

## S1 — Router and TURN deployment (P3.8)

Goal: the router and coturn are reachable over the internet, and two networks pair both directly and
relay-only. Everything else depends on this.

1. Deploy following [PHASE3-GATE.md §1](PHASE3-GATE.md#1-deploy-the-router-and-coturn):
   `.env` with `TURN_SECRET`, `TURN_URLS`, `TURN_REALM`, `TURN_LISTEN_IP`, `TURN_EXTERNAL_IP`;
   `docker compose -f docker-compose.https.yml --profile turn up -d`; open 3478 UDP+TCP and
   49160–49200 UDP; set `TRUSTED_PROXY_CIDRS` to the proxy range.
2. `curl https://router.example.org/health` → `"status":"healthy"`.
3. Set `SIGNAL_ALLOWED_ORIGINS=https://router.example.org` so the browser viewer may open `/signal`.
   Check that a `/signal` request with a foreign `Origin` is refused.
4. Run the IceProbe pair from [PHASE3-GATE.md §2](PHASE3-GATE.md#2-probe-commands) on two carriers:
   (a) normal policy and (b) `--relay-only`. Both sides must print `TURN issued` and end with
   `RESULT ok`.
5. Copy the candidate types, selected pair, RTT and `RESULT` lines into the PHASE3-GATE tables.
6. Check the router log: codes appear only at creation and expiry; no SDP, candidates or credentials.

Pass: (a) and (b) both `RESULT ok`, (b) selects a `relay` pair, logs are clean.
Stop here if (b) fails: S2–S4 over cellular depend on TURN.

## S2 — Desktop to desktop, cross-carrier, consent and overlay (Phase 2, P4.11, Stage 2–4)

Goal: a Mac and a Windows PC on two different mobile carriers hold a full session in both
directions, consent is never bypassed, and the host overlay rules hold.

**Consent and badge (do this first, on LAN, both directions):**

1. Viewer joins by code. The host sees the consent prompt; **nothing streams before Approve**
   (the viewer shows no frame, mouse/keys do nothing).
2. Deny → viewer is disconnected, no frame was ever shown. Repeat and let the prompt sit unanswered:
   nothing streams.
3. Approve → stream starts. The viewing badge is visible and stays on top of other windows.
4. Badge **Stop sharing** ends the session in one click; input stops at once.
5. Reconnect the viewer (kill its network for 10 s, restore): the host must be asked again. No silent
   re-approval.
6. Direct (LAN) path: "Trust new certificate" shows a fingerprint; after trusting, a different
   certificate is refused again.

**Cross-carrier (P4.11):**

7. Mac on carrier A, PC on carrier B (phone tethering). Host on Mac, viewer on PC, by code over the
   router: stream, mouse, keyboard, scroll, clipboard if enabled. Note codec (H.264 or JPEG), selected
   pair (from logs), latency feel.
8. Swap roles (PC hosts, Mac views). Same checks.
9. Force relay (block UDP on one side or use the relay-only setting if exposed) and repeat one
   direction. Note the coturn allocation line from `docker logs`.
10. Network change mid-session (switch the viewer from Wi-Fi to cellular): it reconnects within the
    rejoin window and the host is asked for consent again.
11. Adaptive quality: throttle one side (Network Link Conditioner on Mac) and confirm the stream
    degrades and recovers rather than freezing.

**Overlay and annotations (host anti-scam rules):**

12. Viewer draws pen, arrow, box, oval, text, laser in each palette colour. Host sees them over the
    real screen; they are never part of the captured stream (hide drawings on the host, or record
    the stream on a third viewer: no stroke appears in the video itself).
13. Host removes any annotation; viewer can only update or remove its own; clear-all works from both.
14. Freeze frame from either side shows the same frame on both; resume works.
15. Keyboard-only on the annotation toolbar: Tab reaches every tool and swatch, the focus ring is
    clearly visible on the dark toolbar, the selected swatch keeps its ✓ while focused, and the screen
    reader (VoiceOver on Mac, Narrator on Windows) reads e.g. "Orange, colour 1, shortcut 1, selected".
16. macOS capture exclusion: open a window the host excludes; the host sees "Sharing is paused" and the
    viewer sees the still screen until it closes.
17. Packaged app: launch the release build on a clean machine (no SDK) on each OS.

Pass: steps 1–6 with zero consent bypass; 7–8 succeed across carriers; the rest recorded.

## S3 — Browser Pro Workbench and AI copilot (Phase 5, Phase 6)

Goal: an expert in a browser draws on a live desktop session, bookmarks reach both timelines, and AI
only ever runs with explicit per-session host consent and never produces input.

**Workbench:**

1. Desktop hosts; expert opens `https://router.example.org/viewer/`, enters the code. Host approves.
   Video plays (H.264), no frame before approval.
2. Draw with each tool and colour; the host sees each stroke. Freeze/resume from the browser.
3. Add a bookmark in the browser: it appears on the host's timeline and the browser's, same time.
4. After the session, the host's saved history shows the session with its bookmarks and markers.
5. Try Chrome, Safari and Firefox (one session each is enough). Keyboard-only and screen reader
   pass over the toolbar.

**AI copilot (needs `PW_VIEWER_AI_ORIGINS` and an AI server, e.g. local Ollama with
`OLLAMA_ORIGINS` set to the viewer origin; desktop side uses `PIXELWIZARD_AI_API_KEY` if required):**

6. With `PW_VIEWER_AI_ORIGINS` unset: no AI panel, no AI feature advertised.
7. With it set: the AI panel appears but stays inert until the **host** grants AI consent. The AI
   consent prompt is separate from screen-share consent and names the provider kind.
8. Host declines → nothing is sent to any model (check the AI server's request log: zero requests).
9. Host grants → suggestions appear as text. Check the host timeline records exactly what was sent
   and that it is redacted (put a fake email/number on screen; it must not reach the model).
10. Host revokes mid-session → requests stop immediately; the rest of the session is unchanged.
11. **AI never produces remote input:** during 9–10 the host's mouse and keyboard receive nothing
    that originates from the AI; suggestions are text only.
12. End the session: a redacted summary is produced only if consent was granted.

Pass: 1–3 work; 6–12 show no model traffic without consent and no AI-originated input ever.

## S4 — iOS and Android: Field Camera host and Mobile Expert Viewer (Phase 8)

Goal: the Flutter app pairs with the real router and the desktop/browser peers on real phones. The
flutter_webrtc adapters have never run on a device, so expect first-run fixes here.

Build: `cd mobile/pixelwizard_flutter && flutter run --release
--dart-define=PW_ROUTER_URL=wss://router.example.org/signal` on each phone (Android minSdk 23; iOS
needs signing in Xcode).

**Field Camera host (phone shares, desktop or browser views):**

1. First launch: the camera permission prompt appears with the app's usage text. Deny it → the app
   shows the camera-blocked state and never starts the camera. Note whether it offers a route to
   the system settings.
2. Grant, tap Share my camera → a 6-character code appears.
3. Viewer joins (desktop and, separately, the browser viewer). The consent sheet appears with **Deny**
   focused, no "remember", and a countdown. **No video reaches the viewer before Yes.**
4. Let it time out (60 s) → Deny; viewer disconnected. Dismiss with back/swipe → Deny.
5. Approve → video arrives. Note whether H.264 42e01f negotiated (desktop logs or
   `chrome://webrtc-internals`) and the resolution.
6. Badge strip is always visible with **Stop sharing**; one tap stops video at once on the viewer.
7. Torch on/off (rear camera), zoom 1×/2×/3×, switch camera.
8. Viewer draws: annotations show on the phone's preview only. Confirm on the viewer side that the
   outgoing video has no drawing burned in.
9. Freeze from the phone and from the viewer; both show the same frame.
10. Send the app to the background (home button, then app switcher): sharing pauses and the viewer sees
    it; returning does **not** resume until Resume sharing is tapped.
11. Lock the screen, incoming phone call: sharing pauses or stops; never continues in the background.
12. The viewer tries to send input (desktop viewer mouse/keys): the phone ignores it entirely.

**Mobile Expert Viewer (phone views a desktop host or another phone):**

13. Code entry accepts only `ABCDEFGHJKLMNPQRSTUVWXYZ23456789`, uppercases, rejects 0/O/1/I.
14. Join a desktop host; host approves; desktop screen renders, pinch-zoom works.
15. Draw with P/A/R/E/T/L in all 6 colours; the host sees them at the right place (check accuracy while
    zoomed). Freeze toggle. Bookmark → appears on the host timeline.
16. Touching the screen never moves the host's mouse or types anything.

**Networks and pairing:**

17. Phone on cellular (Wi-Fi off), desktop on a different network: pairs via TURN. Note the selected
    pair.
18. Drop the phone's network for 10 s mid-session: either it rejoins and the host is asked again, or
    the session ends cleanly. Never resumes media without fresh consent.

**Accessibility:**

19. TalkBack (Android) and VoiceOver (iOS): every control is reachable and named as labelled; the
    consent sheet's focus lands on Deny; status changes are announced.
20. Largest system text size (dynamic type): no clipped or overlapping text; touch targets stay usable.
21. Reduce motion / remove animations on: no animated transitions.

Pass: 3–4, 6, 10–12 and 16 with zero consent or input bypass; the rest recorded with device model and
OS version (no personal details).

## Known limits to keep in mind while testing

- The mobile viewer infers host approval from the first message after the handshake; there is no
  explicit "approved" message in the protocol.
- Freeze from a phone uses an RTP timestamp of 0 as the frame reference (no sequence number on video).
- A lost final chunk header on a data channel joins two messages; only the message layer can catch it.
- The mobile host fails closed on any peer disconnect; it does not auto-reconnect a sharing session.
