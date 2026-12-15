# Design System — PixelWizard Connect

Structural definition. This document is the authority for every UI decision across the
Avalonia desktop client, the browser expert viewer, and the Flutter mobile app.

Status: **tokens implemented; Phase 5+ component specs are drafts.** The Avalonia client
carries a first token pass in `avalonia/PixelWizard.AvaloniaClient/Styles/` (`Colors`,
`Spacing`, `Typography`, `Radius`, `Buttons`, `Inputs`), exposed as flat resource keys such as
`Brush.Primary`, `Brush.Error`, `Brush.Warning`, `Brush.Success`, `Space.*`, `FontSize.*`,
`Radius.*`. The three-tier semantic names in §2–§3 (`color.*`, `space.*`) and the generated
`design/tokens.json` pipeline are the target; until that lands, specs below name the semantic
token and, where one exists, the current Avalonia key in parentheses. Values marked
*provisional* remain open. Specs for the Phase 5/6/7 components in §6a and §6b are drafts and
change with the phase work they belong to (see `docs/ADR-002-ai-collaboration-and-timeline.md`).

---

## 1. Product principles

These are not general design advice. They are specific to a remote-support tool and each one
should be checkable against a screen.

**P1 — Assume the user is stressed.** Support happens when something is broken. Nobody opens
this product in a calm, exploratory mood. Every extra step and every ambiguous label lands
on someone already frustrated. Default to fewer choices, larger targets, plainer words.

**P2 — Two users, not one.** The *expert* is a repeat user who wants speed, density, and
keyboard shortcuts. The *field user or customer* may be non-technical, using it once, and
unsure whether they are being scammed. These are different interfaces, not one interface
with a toggle.

**P3 — Consent UI is a safety control, not decoration.** Remote-access scams are an
industry-wide epidemic. The consent dialog and the viewing badge are the last line of
defence. Never optimise them for reduced friction. Friction is the feature.

**P4 — Failure is the common state.** Connection problems will be the most-seen screen in the
product. A spinner and a shrug is the competitor baseline; beating it is cheap and
differentiating. Every failure state names what happened, what it means, and what to try.

**P5 — Convention where trust is at stake; invention where collaboration happens.**
Jakob's Law still governs every trust surface: pairing, consent, the viewing badge, the
session bar, and stop/disconnect follow TeamViewer/AnyDesk conventions exactly, because people
judge "is this safe?" by whether it looks like the products they already know. Novelty there is
a cost, not a feature. Annotation, freeze-frame, bookmarks, the session timeline and the AI
copilot are where the product differentiates, and they may invent freely, provided they never
touch, imitate, cover or restyle a trust surface.

**P6 — Design for the field, not the desk.** One-handed, phone held up, direct sunlight,
gloves, noise, weak signal. Nothing about this can be evaluated sitting at a desk.

---

## 2. Token architecture

Three tiers. Only the middle tier is referenced by application code.

```
Tier 1  PRIMITIVE     radix.blue.9, radix.slate.11, space.4, font.size.3
                      Raw values. Never referenced directly by a component.
   |
Tier 2  SEMANTIC      color.action.primary, color.status.danger, space.inset.md
                      What code and specs reference. Platform-agnostic intent.
   |
Tier 3  COMPONENT     button.primary.background, badge.recording.fill
                      Only when a component needs a value that no semantic token expresses.
                      Use sparingly; a large tier 3 means tier 2 is wrong.
```

**Naming rule: semantic, never literal.** `color.action.primary`, not `blue500`. Literal names
break the moment dark mode arrives or mobile needs a lighter value for sunlight legibility.

### Source of truth

`design/tokens.json`, W3C design-token format. Committed to the repo, not exported from a
design tool — with one developer and no designer, the repo is the single source.

### Generation pipeline

[Style Dictionary](https://styledictionary.com) transforms one JSON source into three outputs:

| Target | Format | Output |
|---|---|---|
| Browser expert viewer | `css/variables` (built-in) | `web/tokens.css` — CSS custom properties |
| Flutter mobile | `flutter/class.dart` (built-in) | `lib/theme/tokens.g.dart` |
| Avalonia desktop | custom format (~30 lines of JS) | `Styles/Tokens.axaml` — `ResourceDictionary` |

`npm run build-tokens` regenerates all three. Generated files are committed so no build
step is required to compile, but CI verifies they match the source — a drift check, so a
hand-edited generated file fails the build.

Two of the three formats ship with Style Dictionary. Only Avalonia needs custom work, and it
is a short function emitting XML.

---

## 3. Color

### Base palette: Radix Colors

Do not hand-pick colors. Radix provides 12-step scales where each step has an assigned role
(backgrounds, hover, borders, overlays, text), APCA-based contrast targets, and matched dark
variants. Radix scales are not to be customised — brand colors are added as extra scales.

**Selected scales** *(provisional — settle in Phase 4.5)*:

| Role | Scale | Why |
|---|---|---|
| Accent | `indigo` | Trustworthy, non-alarming, distinct from status colors |
| Neutral | `slate` | Radix's recommended pairing for indigo |
| Danger | `red` | Disconnects, failures, denied consent |
| Warning | `amber` | Degraded connection, certificate mismatch |
| Success | `green` | Connected, consent granted |

### Semantic mapping

| Token | Light | Dark | Use |
|---|---|---|---|
| `color.bg.canvas` | `slate.1` | `slateDark.1` | App background |
| `color.bg.surface` | `slate.2` | `slateDark.2` | Cards, panels |
| `color.border.subtle` | `slate.6` | `slateDark.6` | Dividers |
| `color.border.strong` | `slate.8` | `slateDark.8` | Input borders |
| `color.text.primary` | `slate.12` | `slateDark.12` | Body text |
| `color.text.secondary` | `slate.11` | `slateDark.11` | Labels, hints |
| `color.action.primary` | `indigo.9` | `indigoDark.9` | Primary buttons |
| `color.action.primaryHover` | `indigo.10` | `indigoDark.10` | Hover |
| `color.status.danger` | `red.9` | `redDark.9` | Errors, disconnect |
| `color.status.warning` | `amber.9` | `amberDark.9` | Degraded states |
| `color.status.success` | `green.9` | `greenDark.9` | Connected |

### Reserved: the session-active color

The viewing badge and any "you are being viewed" indicator use a **dedicated, unmistakable
color used nowhere else in the product**. Reusing the accent or a status color here means the
single most safety-critical signal blends into ordinary UI. Candidate: `red.9` reserved
exclusively, with `color.status.danger` remapped to a different scale.

Decide in Phase 4.5. It is a security decision, not an aesthetic one.

---

## 4. Typography

System fonts on every platform. No bundled webfont: it costs download size, adds a licence to
track, and buys nothing users will notice.

| Platform | Stack |
|---|---|
| Avalonia | Inter (already bundled) → system fallback |
| Browser | `system-ui, -apple-system, Segoe UI, Roboto, sans-serif` |
| Flutter | Platform default (SF Pro / Roboto) |

**Scale** (1.25 ratio, rounded) *(provisional)*:

| Token | Size | Use |
|---|---|---|
| `font.size.1` | 12 | Captions, timestamps |
| `font.size.2` | 14 | Body, labels — the default |
| `font.size.3` | 16 | Emphasised body; **minimum for field-user-facing text** |
| `font.size.4` | 20 | Section headings |
| `font.size.5` | 25 | Screen titles |
| `font.size.6` | 31 | Connection code display |

**Rule:** any text a non-technical field user must read under stress is `font.size.3` or
larger. This includes the consent dialog, connection codes, and every error message.

---

## 5. Spacing, radius, motion

**Spacing** — 4px base: `space.1`=4, `2`=8, `3`=12, `4`=16, `5`=24, `6`=32, `7`=48, `8`=64.

**Radius** — `radius.sm`=4 (inputs), `radius.md`=8 (buttons, cards), `radius.lg`=16 (modals),
`radius.full`=9999 (pills, avatars).

**Touch targets** — minimum 44×44 (Apple HIG / WCAG 2.2). **Field app minimum 56×56**: gloves,
motion, sunlight.

**Motion** — `duration.fast`=150ms (hover, focus), `duration.base`=250ms (panels, modals),
`duration.slow`=400ms (screen transitions). Respect `prefers-reduced-motion`. Never animate
anything that delays a user under stress.

---

## 6. Component catalog

Specifications, implemented three times. A spec is complete when three implementations built
from it independently would match.

| Component | Desktop | Browser | Mobile | Notes |
|---|---|---|---|---|
| Button (primary/secondary/danger/ghost) | ✓ | ✓ | ✓ | States: default, hover, active, focus, disabled, pending |
| Text input | ✓ | ✓ | ✓ | Label, hint, error, disabled |
| Connection code display | ✓ | ✓ | — | Monospace, grouped, one-tap copy |
| Modal / dialog | ✓ | ✓ | ✓ | Escape = cancel; never Escape = confirm |
| **Consent dialog** | ✓ | — | ✓ | See §7. Own spec, not a modal variant |
| **Viewing badge** | ✓ | — | ✓ | Always-on-top, non-dismissable while active |
| Status pill | ✓ | ✓ | ✓ | Connected / connecting / degraded / failed |
| Session toolbar | ✓ | ✓ | ✓ | Follows TeamViewer/AnyDesk convention (P5, trust surface) |
| Error panel | ✓ | ✓ | ✓ | What happened / what it means / what to do |
| Annotation toolbar | ✓ | ✓ | ✓ | Phase 5. Pro Workbench. Spec §6b.1 |
| **Host annotation overlay** | ✓ | — | — | Phase 5. Calm Helper. Safety-adjacent. Spec §6b.2 |
| Freeze-frame control | ✓ | ✓ | ✓ | Phase 5. Both peers show state. Spec §6b.3 |
| Bookmarks | ✓ | ✓ | — | Phase 5. Spec §6b.4 |
| Session timeline pane | ✓ | ✓ | — | Phase 5. Pro Workbench. Spec §6b.5 |
| AI copilot panel | ✓ | ✓ | — | Phase 6. Pro Workbench only. Spec §6b.6 |
| **AI consent step** | ✓ | — | — | Phase 6. Host modal. Own spec in §7, not a modal variant |
| Camera viewfinder | — | — | ✓ | Phase 8 |

**Every component spec states:** name, variants, states, min dimensions, tokens used,
keyboard behaviour, screen-reader label, and what it does at the smallest supported size.

---

## 6a. Role modes

P2 made concrete. The two roles get **separate interfaces chosen by role, not a toggle or a
"simple/advanced" switch**. A role is determined by what the person is doing in the session
(hosting vs viewing), never by a preference, so a helped person can never land in the expert
UI and an expert cannot accidentally weaken what the host sees.

| | **Calm Helper** (host, the person being helped) | **Pro Workbench** (expert; desktop viewer and browser viewer) |
|---|---|---|
| Goal | Feel safe, understand what is happening, stay in control | Diagnose fast, show the person where to look, keep a record |
| Language | Plain words, no jargon, `font.size.3` minimum (`FontSize.Md` or larger) | Terse labels, technical terms allowed, `font.size.2` body |
| Density | Low. One decision per screen. Few controls | High. Panels, toolbars, timeline, side-by-side |
| Targets | 56x56 on touch hosts; 44x44 minimum on desktop; primary actions larger | 32x32 minimum on desktop with pointer; 44x44 on touch |
| Shortcuts | None required. Everything reachable by pointer; keyboard Tab order always works | Single-key shortcuts for tools, freeze, bookmark (see §6b); discoverable in a shortcut sheet (`?`) |
| Always visible | Viewing badge, **Stop sharing** (always one action away, never hidden in a menu) | Connection status pill, session timer, consent state (screen share, input control, AI) |
| Sees what the other side does | Viewing badge; "Helper is drawing" indicator while annotations are visible; "AI assistant is on" indicator while AI consent is active | Whether the host has hidden annotations; whether the host has revoked AI; frozen state |
| Can do in one action | Stop sharing; hide or clear all annotations; revoke AI | Pick a tool; freeze; add bookmark; copy suggestion text locally |
| Never offered | Technical settings, bitrate, codec, timeline filters, anything that changes what the expert can see beyond stop/hide/revoke | Anything that changes host-side consent, approves on behalf of the host, or reaches the host's input without the consent path |

### Indicators the host always sees (Calm Helper)

All three live in or attached to the viewing-badge area and follow §7 badge rules where
applicable. None can be dismissed by the remote side.

| Indicator | Shown when | Text (plain language, `font.size.3`) | Notes |
|---|---|---|---|
| Viewing badge | A viewer is connected, always | "{Name} is viewing your screen" | Reserved session-active color (§3). Existing §7 rules. Never covered by annotations |
| Helper is drawing | Remote annotations are currently visible or arriving | "{Name} is drawing on your screen" with a **Hide** action | Icon plus text, not color alone. Hide is one action; see §6b.2 |
| AI assistant is on | AI consent is active for this session | "An AI assistant is helping {Name}. Sent: {scopes}" with a **Turn off** action | Revoke is one action, takes effect immediately (ADR-002). Absent entirely when AI is off |

Accessibility for the indicators: each is a labelled region announced politely when it
appears (`aria-live=polite` on the browser; the platform equivalent on Avalonia/Flutter); the
Hide, Turn off and Stop sharing actions are real buttons with visible text labels, reachable
in the first Tab cycle of the session surface.

### Pro Workbench layout

Primary region is the remote screen. Annotation toolbar docks at an edge; timeline and copilot
are collapsible side panes (collapsed by default on small windows; the remote screen always
wins space). Keyboard shortcuts are global within the viewer except while a text field has
focus. Smallest supported window: toolbar collapses to icon-only, panes become tabs.

---

## 6b. Collaboration components (Phase 5-7, drafts)

Convention (P5) does not constrain these, but the safety rules do: nothing here may overlap,
imitate or restyle the consent dialog, the viewing badge or the session bar. **Nothing in this
section can generate input on the remote machine. Annotations are visual only, and no AI
output is ever wired to input, clipboard sync or any action on the remote machine.**
Protocol and semantics are in `docs/ADR-002-ai-collaboration-and-timeline.md` and
`docs/PROTOCOL.md`; this section covers only appearance and behaviour.

### 6b.1 Annotation toolbar (Phase 5, Pro Workbench)

Variants: docked vertical (desktop/browser, default), docked horizontal, collapsed icon-only.
Not shown to the host; the host has the overlay controls in §6b.2.

| Group | Contents |
|---|---|
| Tools | **Stroke** (freehand, `P`), **Arrow** (`A`), **Rectangle** (`R`), **Ellipse** (`E`), **Text** (`T`, label, max **120 characters**, counter shown from 100), **Laser** (`L`, ephemeral pointer, hold to show, never stored) |
| Color | Fixed palette, indexed on the wire (`colorIndex` 0-5): 0 orange `#F97316`, 1 cyan `#06B6D4`, 2 magenta `#D946EF`, 3 yellow `#EAB308`, 4 lime `#84CC16`, 5 white `#FFFFFF`. None is the reserved session-active red; marks get a dark halo so they read on any frame. Every client renders index N with the same color. Keys `1`-`6` |
| Width | Three widths (thin/medium/thick). `[` and `]` step down/up |
| Edit | **Undo** (`Ctrl/Cmd+Z`) removes the last annotation this author added; **Clear all** (`Shift+Delete`, with a confirm because it is broadcast to the host); **Delete** removes the selected annotation |
| Mode | `Esc` returns to the pointer tool, and never ends the session |
| Related | Freeze (`F`, §6b.3) and Bookmark (`B`, §6b.4) are adjacent in the same toolbar but are separate controls |

- States: *default*, *tool active* (filled, plus a text label in the status line), *disabled*
  (host has not advertised annotations, or session not yet approved; tooltip says why: "Waiting
  for the other person to approve" / "The other side does not support drawing"), *host hidden*
  (host chose to hide annotations; tools stay usable but a persistent notice says "Hidden on the
  other screen", and new marks are not drawn there until the host shows them again), *frame
  aged out* (notice: "Showing on live screen; the frozen picture is no longer available").
- Empty state: no annotations yet, toolbar visible with the pointer tool active, no message.
- Error state: a send failure shows an inline error with retry; the mark is kept locally and
  flagged "not delivered".
- Text tool: UTF-8, max 120 characters, single style (no font choices); the counter turns
  `Brush.Warning` at 110 and blocks input at 120.
- Accessibility: roving-tabindex toolbar (`role="toolbar"`, arrow keys move, Tab leaves). Every
  tool is a button with an accessible name and its shortcut in the label (for example "Arrow,
  shortcut A"); tool state exposed as pressed. 3:1 contrast on icon boundaries; focus ring visible
  on every button (§8). Shortcuts are single keys and are **off while a text field has focus**
  (WCAG 2.1.4: the shortcut sheet lists them, and a setting turns single-key shortcuts off).
  Drawing itself needs a pointer; the keyboard-only equivalent is the Text tool placed at the
  last cursor position, and Arrow/Rect placed by arrow keys with Enter to commit.
- Min size: 32x32 buttons (pointer), 44x44 on touch. Tokens: `Brush.Toolbar.Bg`,
  `Brush.Toolbar.Surface`, `Brush.Toolbar.Hover`, `Brush.Toolbar.Text`, `Radius.Md`.

### 6b.2 Host annotation overlay (Phase 5, Calm Helper)

Annotations are drawn on the host's real screen. A remote party could use that to fake a
dialog or a "click here" prompt, so the overlay is a **safety-adjacent component** and its
rules are not negotiable without deliberate review (same bar as §7).

Rules:
1. **Visibly framed and tinted as remote.** A thin frame in a dedicated annotation color around
   the shared screen area, and every mark is drawn with a consistent tint or outline, with a
   label "Drawn by {Name}" attached to the overlay. This color is distinct from the reserved
   session-active color and from status colors.
2. **Never covers or obscures the viewing badge or any consent UI.** The overlay window sits
   *below* the badge and the consent dialog in z-order, and marks are clipped away from the
   badge area. If a mark would fall under either, it is not rendered there.
3. **No system-looking chrome.** Marks are only the six primitives (stroke, arrow, rectangle,
   ellipse, text label, laser). No images, no arbitrary fonts, no filled opaque panels that
   could imitate a dialog. Text labels use **one fixed annotation style** (fixed font, size
   and colors), chosen so it cannot be mistaken for OS or app text; text is capped at 120
   characters and never interpreted as markup or links.
4. **Click-through.** The overlay never captures input and never generates input. Pointer and
   keyboard events pass to the windows underneath; it has no focus.
5. **One-action hide or clear.** A **Hide drawings** control (and **Clear drawings**) is always
   visible next to the "Helper is drawing" indicator (§6a), reachable by keyboard, and takes
   effect at once on the host's screen. Hide is reversible by the host; the remote side only
   sees that the host has hidden them.
6. **Dropped before approval and after stop/revoke**, exactly as input is: no overlay is
   created and no annotation is stored before the host approves; stop/revoke removes all marks.
7. Laser pointer is ephemeral: drawn while held, gone on release, never stored.

States: *none* (no overlay, no indicator), *visible* (frame, tint, label, indicator), *hidden by
host* (no marks, a small "Drawings hidden. Show" control remains), *frame aged out* (host
sees marks on the live screen with a notice: "Drawn on the live screen"), *error* (a malformed
annotation is ignored, logged to the timeline as an error, nothing shown).

Accessibility: the overlay is decorative to the OS accessibility tree except its label and the
Hide/Clear controls, which are labelled buttons; the "{Name} is drawing" notice is announced
politely and never steals focus. Contrast: marks are outlined (light halo on a dark stroke)
so they stay visible on any background without relying on color alone. Respects reduced
motion: no animated fade for laser trails.

### 6b.3 Freeze-frame control (Phase 5)

Two distinct modes, labelled differently so nobody confuses them:

| Mode | What it does | Protocol | Who sees it |
|---|---|---|---|
| **Pause my view** (local freeze) | The viewer pauses its own picture. Video keeps flowing underneath | None | Only the person who pressed it |
| **Freeze for both** (shared freeze) | Both peers show the **same frame** until unfrozen. Video keeps flowing underneath so unfreeze is instant | `FreezeFrame`, either side may request | Both |

- Shortcut: `F` toggles the viewer's shared freeze; `Shift+F` toggles local-only pause.
- **Clear frozen state on both peers:** a banner at the edge of the remote-screen region reads
  "Frozen for both ({Name} froze this)" or "Paused (only you)", with the matching icon and a
  visible **Resume** button. Never signalled by color alone. On the host, the banner follows
  Calm Helper rules (plain words, large Resume, `font.size.3`), and the host may always
  resume, because a frozen screen must never block the host's own ability to see what is
  happening. On the host, a freeze must never hide the viewing badge or "Stop sharing".
- States: *live*, *frozen (shared)*, *paused (local)*, *pending* (request sent, awaiting the
  other side; times out to *live* with a message), *disabled* (peer did not advertise freeze;
  only local pause offered), *aged out* (the host no longer holds the frame; message
  "Couldn't freeze the same picture. Showing live").
- Accessibility: the freeze button is a toggle button with pressed state and an accessible
  name that changes ("Freeze for both" / "Resume"); state changes announced politely;
  reduced motion respected (no flash on freeze).
- Min size 44x44 on touch hosts. Tokens: `Brush.Info` family for the banner, `Brush.Warning` when
  pending.

### 6b.4 Bookmarks (Phase 5)

- **Add with one key:** `B` (Pro Workbench), or one visible button. Adds at the current frame
  (or the frozen frame when frozen). No dialog blocks the add; the label field opens inline
  afterwards and may be left empty.
- Fields: **label** max 80 characters, **note** max 2000 characters (treated as personal
  data; see ADR-002 sensitivity), optional tags (local-only in this revision; not sent to the other peer). Counters on both fields.
- Thumbnail: rendered locally by each peer from its own frame buffer, never sent over the wire.
- **List:** newest first or by time, each row shows thumbnail, label, time offset, author role
  (icon plus text). **Jump:** Enter or click seeks the timeline pane to the event and shows the
  frame reference (it does not rewind the live stream). Edit and remove are available to the
  author only (the receiving peer enforces this; ADR-002 B3).
- Shown **inline in the timeline** (§6b.5) and on both peers (add/update/remove mirrored).
- States: *empty* ("No bookmarks yet. Press B to mark this moment."), *loading* (thumbnails
  fill in; placeholder swatch), *error* (a send failure keeps the bookmark local with a
  "not shared yet" tag and a retry), *thumbnail unavailable* (frame aged out; placeholder with
  the text label), *disabled* (before approval, or peer lacks the feature).
- Accessibility: the list is a labelled listbox; each row's accessible name is "Bookmark:
  {label}, {time}, by {role}"; add confirmation is announced politely; fully keyboard operable
  including edit and remove (Delete with confirm).
- Host (Calm Helper): sees a small plain notice "{Name} marked this moment" and has no
  bookmark controls; bookmark detail is available on request, not pushed.

### 6b.5 Session timeline pane (Phase 5, Pro Workbench)

An append-only, read-only list of what happened in this session on this peer, newest at the
bottom, auto-scrolling unless the user scrolled up.

- **Event list:** each row has time offset (and absolute time on hover), a kind icon plus text,
  source (Host, Viewer, System, AI), a severity marker, and a short summary. Sensitive text
  is shown masked until revealed locally.
- **Filters:** by **kind** (lifecycle, consent, transport, errors, input control, annotation,
  freeze, bookmark, AI, chat) and by **severity** (Info, Warning, Error). Multi-select; filter
  state shown as chips with a clear-all. A one-key toggle `E` shows **errors only**.
- **Bookmarks inline:** bookmark rows are visually distinct (icon, label in bold) and are
  jump targets.
- **Errors visible:** an Error-severity event is never filtered out silently: when a filter hides
  errors, the pane header shows "{N} errors hidden" as a button that reveals them. Handler and
  transport errors appear here instead of only in debug output. Errors use `Brush.Error`
  plus an icon, never color alone.
- States: *empty* ("Nothing has happened yet. Events appear as the session goes on."),
  *loading* (when a saved session is opened: skeleton rows), *error* (the log file could not be
  written: a persistent banner, "This session isn't being saved", the live list keeps working),
  *no matches* (a filter matches nothing: "No events match. Clear filters").
- Accessibility: list is a `role="log"` region for new events with polite announcements
  **throttled** (never read every transport event; Warning and Error announce, Info does
  not); arrow keys move between rows, Enter on a bookmark jumps, `Ctrl/Cmd+F` focuses a text
  filter; row contrast 4.5:1; severity has text and icon.
- Host side: Calm Helper does not get this pane by default. The host can see **what was sent to
  the AI** (§6b.6) and the consent history, in plain words, from the same surface as the
  indicator, never an expert-style event list.

### 6b.6 AI copilot panel (Phase 6, Pro Workbench only)

Never shown to the host and never rendered in Calm Helper. It exists only on the expert's
side. It is **off by default** and does nothing until the expert enables it **and** the host
has granted AI consent (§7, AI consent step).

- **Every item is labelled AI-generated.** Each suggestion, summary or note carries a visible
  "AI-generated" label with an icon, repeated on each item (not once per panel), so a copied
  or screenshotted item still reads as AI output. Text-only, plain visual style that cannot
  be mistaken for a human message or a system notice.
- **Suggestions are text.** A suggestion is a sentence or a short step list for the *human
  expert to read*. Any command text is shown as read-only text.
- **No buttons that act on the remote machine.** There is no "Run", "Apply", "Type this" or
  "Send to host" control, and no AI output type can represent mouse, keyboard or clipboard
  action. **Copy to local clipboard is allowed** ("Copy text", copies to the expert's own
  clipboard only, never synced to the host).
- **Shows consent state and scopes** at the top of the panel at all times: one of
  *Off*, *Waiting for the other person's permission*, *Allowed: {scopes}*, *Declined*,
  *Turned off by the other person*. The scopes are listed as the same plain sentences the host
  saw (see §7), and the provider (local or cloud, and destination).
- Footer: "Suggestions can be wrong. Check before you act." (`font.size.2`.)
- States: *off* (explains what enabling does, with an **Enable** button that only *requests*
  consent), *waiting*, *granted-idle* ("Ready. No suggestions yet"), *working*
  (skeleton item, cancelable), *error* (provider unreachable, quota or timeout; plain cause and
  retry; the session itself is unaffected), *declined* or *revoked* (panel clears, shows
  who stopped it and when, and sends nothing), *disabled* (feature not advertised by the other
  peer).
- On revoke the panel stops immediately, drops any queued context, and keeps already-shown
  items visible and labelled so the expert's record is not rewritten.
- Post-session summary: shown to the expert, labelled AI-generated, saved locally, and
  offered to the host as text which the host may decline.
- Accessibility: panel is a labelled `region`; new items announced politely; the
  AI-generated label is real text in the accessible name of each item ("AI-generated
  suggestion: ..."); fully keyboard operable; contrast 4.5:1; never color alone.

---

## 6c. Mobile client (Phase 8)

Flutter, iOS and Android. Two flows, chosen on Home. The Hello `Role` is `ShareOnly`
(PROTOCOL: no input surface). **The phone never accepts remote input and the mobile viewer
never sends any.** The only thing a helper can put on a phone is annotations, drawn on the
local preview. Colour and spacing tokens are the Avalonia/browser values
(`router-server/viewer/tokens.css`), exposed in Dart under the same names.

### 6c.0 Rules for every mobile screen

- **Targets:** every interactive element is at least **56x56 dp**, with at least 8 dp between
  targets. A smaller glyph still gets a 56 dp hit area, not just padding.
- **Text:** body and status text is **16 sp minimum** (`font.size.3`), never thinner than w500.
  Titles are `font.size.5` w700. Codes are `font.size.6` or larger, monospace, w700.
- **Dynamic type to 200%:** do not clamp `MediaQuery.textScaler` below 2.0. Buttons use `minHeight`,
  rows wrap, screens scroll. Stop sharing and the badge never clip (6c.4).
- **Sunlight:** high contrast only. Home is light. Camera and viewer screens are always dark
  (`Brush.Toolbar.Bg` `#0F172A`, `Brush.Toolbar.Text` `#E2E8F0`). Text over video always sits on a
  scrim. No grey-on-grey, and no hairline border as the only affordance.
- **Contrast (WCAG 2.2 AA):** 4.5:1 text, 3:1 icons and boundaries. The badge matches the desktop badge:
  `Brush.Session.Text` `#FFFFFF` on `Brush.Session.Bg` `#1F1F1F` is **16.1:1**, framed by a 3 dp
  `Brush.Session.Active` `#EF4444` border and dot (a boundary, 3:1 needed: 4.4:1 on `#1F1F1F`). Text is
  never set on the red itself (white on it is 3.8:1). Overlay controls use `Brush.Overlay.Scrim` `rgba(15,23,42,0.8)`: `#E2E8F0` text on the scrim
  over a pure white frame is **9.5:1**, the worst case.
- **Reduced motion:** when `MediaQuery.disableAnimations` is true (iOS Reduce Motion maps to it) every
  duration is 0: no fades, slides or animated sheets, and progress indicators are static. **The badge never pulses in any mode.**
- **Never colour alone:** every state pairs colour with an icon and text.
- **Announcements:** status changes are polite live regions (`Semantics(liveRegion: true)`, or
  `SemanticsService.announce` with `Assertiveness.polite`). Assertive is only for the consent sheet
  appearing. A status change never moves focus.
- **Safe area:** `SafeArea` on all edges. Portrait is primary. Landscape keeps the hierarchy, with controls on the trailing edge.
- **Copy:** plain words ("helper", "your camera", "code"). "Session", "peer" and "WebRTC" never appear.

### 6c.1 Home and code entry

```
+--------------------------------+
|  PixelWizard Connect           |
|  [ Share my camera            ]|  primary (Brush.Primary), min 96 dp
|    Someone helps you see and   |
|    point at things.            |
|  [ Help someone               ]|  outlined, 2 dp Border.Strong, Text.Primary label
|    Enter the 6-character code. |
|  [ About ]                     |
+--------------------------------+
```

- Two full-width cards, each one button. **Share my camera** starts Field Camera Host (Calm Helper).
  **Help someone** opens code entry (Expert Viewer).
- Semantics: "Share my camera. Someone helps you see and point at things." and "Help someone.
  Enter the 6-character code." Focus order: title, Share, Help, About.

```
|  Enter the code                |
|  [K][7][3][M][Q][9]            |  6 boxes, 56 dp, font.size.6 mono
|  [ Paste code ]   [ Join ]     |
```

- One hidden `TextField` drives six boxes and takes focus on open, with `autocorrect: false`,
  `enableSuggestions: false`, `textCapitalization: characters`.
- **Alphabet matches the router** (`router-server/main.go` `codeChars`):
  `ABCDEFGHJKLMNPQRSTUVWXYZ23456789`, length 6, so there is no `0 O 1 I`. Input is upper-cased and
  spaces and hyphens are stripped. A character outside the alphabet is dropped, never converted,
  with a polite note: "Codes never contain 0, O, 1 or I."
- **Paste code** (56 dp) reads the clipboard only on tap, normalises as above, and fills the boxes. If the
  result is not exactly 6 valid characters nothing is filled and the note reads "That isn't a code.
  Codes have 6 letters and numbers." Long-press paste in the field behaves the same.
- **Join** is disabled until 6 valid characters ("Join, dimmed. Enter all 6 characters").
  Box semantics: "Character 3 of 6, M" or "Character 3 of 6, empty". "6 of 6 entered" is announced once.

### 6c.2 Field Camera Host: waiting

```
|  Your code                     |
|  K 7 3 M Q 9                   |  font.size.6+, mono, w700
|  Tell your helper this code.   |
|  Waiting for your helper...    |
|  [ Copy code ]  [ Cancel ]     |
```

- The code is one semantics node: "Your code is K, 7, 3, M, Q, 9". "Waiting for your helper..." is a polite live region.
- Expiry: "This code has run out. Get a new one." with **New code**. Cancel returns to Home and releases the
  camera. Nothing is sent before consent.
- The camera permission is requested only after **Share my camera**, preceded by one sentence: "PixelWizard
  needs your camera so your helper can see what you see."

### 6c.3 Consent dialog (mobile)

```
| +----------------------------+ |
| | Let your helper see your   | |  modal bottom sheet, radius.lg
| | camera?                    | |
| | Not your screen. Only the  | |
| | camera.                    | |
| | Your helper can draw on    | |
| | your screen. They can't    | |
| | control your phone. Your   | |
| | phone never accepts taps   | |
| | or typing from anyone else.| |
| | Asked at 14:32. Stops in   | |
| | 60 s if you don't answer.  | |
| | [ No, don't share        ] | |  default focus, filled
| | [ Yes, share my camera   ] | |  outlined
| +----------------------------+ |
```

- `showModalBottomSheet(isDismissible: false, enableDrag: false)`. Tapping outside does nothing.
  Android back and iOS swipe-back mean **Deny**.
- **Deny is the default and the primary safe action:** first in focus order, larger, filled
  (`Brush.Primary`). Yes is below, outlined, and needs a deliberate tap. No "remember", no
  "always", no checkbox.
- **Timeout means deny:** 60 s, with the remaining time as text, refreshed every 5 s. At zero the sheet closes and
  nothing is shared: "You didn't answer, so nothing was shared." A timeout can never accept.
- The helper's name is untrusted text: plain text, truncated at 40 characters.
- All text at `font.size.3` or larger. The sheet is announced assertively on appear. It is a focus-trapped
  route (`Semantics(scopesRoute: true, namesRoute: true)`), reading order: title, what is shared, what
  is not, time, No, Yes. Nothing behind it is reachable.

### 6c.4 Field Camera Host: active

```
+--------------------------------+
|[eye] Your helper is viewing    |  Viewing Badge, Brush.Session.Bg + Active border
|      your camera [Stop sharing]|  >= 56x56
+--------------------------------+
|     full-bleed camera preview  |
|       (helper's marks)         |
| Helper is drawing [Hide][Clear]|  scrim row
| [Torch] [1x|2x] [Flip] [Freeze]|  scrim row, 56 dp each
+--------------------------------+
```

- **Viewing Badge strip:** top of the screen, inside the safe area, full width, `Brush.Session.Bg` fill with a 3 dp
  `Brush.Session.Active` border and a red dot (as on the desktop badge), `Brush.Session.Text` text, `font.size.3` w700, eye icon plus "Your helper is viewing your camera". It is part of
  the layout column above the preview, not an overlay, so nothing can cover it. It has no close, collapse or
  swipe-away, never pulses, and is exempt from any tap-to-hide-controls behaviour.
- **Stop sharing** sits in the strip: at least 56x56, visible text, `Brush.Toolbar.Bg` fill with white
  text and a visible border. One tap, no confirmation. At 200% text the strip becomes two
  rows (message, then a full-width Stop sharing). Neither clips; the preview shrinks instead.
- Semantics: the strip is a live region labelled "Your helper is viewing your camera"; Stop sharing is a button. Focus
  order: badge, Stop sharing, drawing actions, camera controls.
- **Controls** (on `Brush.Overlay.Scrim`, icon plus visible label, toggles expose `toggled`):
  **Torch** ("Torch on" / "Torch off", hidden if the device has none); **Zoom** (1x / 2x segmented, plus a
  slider on long press, announced "Zoom 2 times"); **Switch camera** ("Use front camera" / "Use rear
  camera"); **Freeze for both / Resume** (6b.3, banner "Frozen for both (your helper froze this)"). The host can always Resume.
- **Annotations:** drawn by a Flutter overlay above the local preview only. They are **never burned into
  the outgoing video**, which is the camera source and not the widget tree. Marks use the 6b.1 palette with a
  dark halo and the one fixed text style (6b.2 rule 3). The overlay is `IgnorePointer`. While marks exist, a scrim row
  shows "Your helper is drawing on your screen" (polite) with **Hide drawings** (becomes "Show drawings") and
  **Clear drawings**, both 56 dp. Hidden shows "Drawings hidden. Show".
- **Backgrounded:** on `AppLifecycleState.inactive/paused` the camera stops and nothing is sent. On return a
  `Brush.Warning` notice with icon and text reads "Sharing is paused. your helper can't see your camera." with
  **Resume sharing** (56 dp) and **Stop sharing**. Nothing resumes by itself. The badge reads "Sharing paused"
  meanwhile, never "viewing". The helper sees "Your helper paused sharing". Announced politely.

### 6c.5 Mobile Expert Viewer

Full-screen states, each a polite live region with a 56 dp **Cancel**: *Joining* "Joining with K73MQ9...";
*Connecting* "Connecting to the camera..."; *Waiting* "Waiting for them to say yes..."; *Denied* "They said
no. Nothing was shared."; then *Live*.

```
| Your helper's camera - connected [Leave]|
|   remote view: fit, pinch-zoom |
| (Frozen for both        Resume)|
| Pan Pen Arrow Box Oval Text Laser  (scrolls)
| ( )( )( )( )( )( )  colours    |
| [Undo] [Clear all] [Freeze] [Mark]
```

- **Remote view:** `InteractiveViewer`, fit by default, pinch 1x to 5x, double-tap resets. Pan and zoom change
  **only your local view**. Annotation points are normalised 0..1 of the frame (PROTOCOL), so they hold at any zoom.
- **No remote input.** In every tool nothing is forwarded to the host. In **Pan** (the default; "Pointer/Pan")
  a one-finger drag pans, two fingers zoom. In drawing tools one finger draws and two fingers pan and zoom.
- **Tools** (single-select toggles, icon plus visible label, 56 dp, `selected` exposed): Pan, **Pen** (P),
  **Arrow** (A), **Box** (R), **Oval** (E), **Text** (T), **Laser** (L). Letters appear only as tooltips and
  semantics hints ("Arrow. Shortcut A on a keyboard"). Touch has no keys.
- **Colours:** six 56 dp swatches, `colorIndex` 0 to 5: `#F97316` orange, `#06B6D4` cyan, `#D946EF` magenta,
  `#EAB308` yellow, `#84CC16` lime, `#FFFFFF` white (tokens `--ann-0..5`). The selected swatch has a thick
  `Brush.Toolbar.Text` ring plus a check mark, and "selected" is spoken. Never red.
- **Text tool:** with Text selected, a tap places the anchor and an inline field opens and takes focus **only after
  that tap** (never on tool select or screen entry). Max **120 characters**, counter from 100 (`Brush.Warning` at
  110, input blocked at 120). **Done** commits, **Cancel** discards. One fixed style.
- **Undo** removes your last mark. **Clear all** asks first, in a sheet that outside taps do not dismiss:
  "Clear all drawings for both of you?" with **Clear all** and **Keep drawings** (default).
  **Freeze for both / Resume** is a toggle with a banner (6b.3). **Add bookmark** adds at once, then opens an inline
  optional label field, **80 characters max** (counter from 70), with **Done** and **Skip**. "Bookmark added" is polite.
- Disabled, with the reason as text: "Waiting for them to say yes", "Their app can't show drawings". If the host hid
  marks: "Hidden on their screen."
- Focus order: status, Leave, remote view, tools, colours, Undo, Clear all, Freeze, Mark. The view is labelled
  "Your helper's camera, live. Pinch to zoom". For a desktop share the title is "Your helper's screen".

### 6c.6 Failure, reconnecting, ended

Each is a status panel with icon, title, one plain sentence and 56 dp actions, announced politely (assertively
only when sharing has stopped).

| State | Title and body | Actions |
|---|---|---|
| Can't connect | "Couldn't connect. Check your internet and the code, then try again." | **Try again**, **Back** |
| Bad code | "That code didn't work. It may have run out or been typed wrong. Ask for a new one." | **Enter code again**, **Back** |
| Reconnecting | "Connection lost. Trying again..." Viewer: "The picture is paused." Host: "Your helper can't see your camera right now." Badge reads "Not sharing right now" | **Stop sharing** (host), **Leave** (viewer) |
| Reconnected | "Back online." Clears after 3 s | none |
| Host ended | "Your helper stopped sharing. The session is over." | **Done** |
| You stopped | "Sharing stopped. Your camera is off. Nobody can see it." | **Done** |
| Camera blocked | "Camera is off for this app. Turn it on in Settings to share." | **Open Settings**, **Back** |

After 60 s of failed reconnecting the session ends with "Connection lost" and the camera is released.

---

## 7. Safety-critical UI

These have stricter rules than the rest of the product and change only with deliberate review.

### Consent dialog
- Shows the connecting endpoint and the timestamp
- **Deny is the default focus.** Enter must not grant consent
- Escape = Deny
- No "don't ask again" — unattended access does not exist and must not be simulated
- Text at `font.size.3` minimum, plain language, no jargon
- Never auto-dismiss, never time out into acceptance
- Never reduce friction here to improve conversion
- Mobile (§6c.3): a non-dismissible modal sheet, back and swipe-back deny, and a visible 60 s timeout means **deny** (it never accepts). It says "your camera, not your screen" and that the phone never accepts remote input

### AI consent step (Phase 6, host)

A separate modal on the host. It appears only **after** screen-share consent has been
granted and is **never combined with, merged into, or shown alongside** that dialog. It is
a safety control under P3: friction is the feature.

- **Separate and after.** Screen-share approval must already have happened. The AI request
  is never a second checkbox on the first dialog, and a refusal of AI never affects the session.
- **Default focus is "Don't allow".** Enter does not grant. Escape and the window close
  button both **deny**.
- **Names where text goes:** the provider kind (**local on the helper's computer** or
  **cloud**), and, for cloud, the destination host name, in plain words. Changing provider
  mid-session requires a new consent.
- **Scopes as plain sentences,** each independently choosable and off until ticked:
  "Let the AI see a redacted list of what happens in this session" (`Timeline`) and
  "Let the AI read the words on your screen, with personal details removed on your computer
  first" (`ScreenText`).
- **States what will never be sent:** "Pictures of your screen are never sent to the AI." and
  "Your mouse and keyboard are never sent, and the AI can never control your computer."
- **Per session, no remember option.** There is no "don't ask again", no "always allow", and
  no pre-ticked scope. Consent ends when the session ends.
- **Revocable in one action from the viewing badge** ("Turn off AI assistant"), effective
  immediately; the "AI assistant is on" indicator (§6a) is present for as long as consent is
  active.
- Text at `font.size.3` minimum, plain language, never auto-dismisses, never times out into
  acceptance, same visual family as the consent dialog, with the AI request clearly titled so
  it cannot be mistaken for it.
- Accessibility: modal focus trap, labelled title and description, the scopes are labelled
  checkboxes, the focus-first control is the **Don't allow** button, screen reader reads the
  provider kind and destination before the scopes.

### Viewing badge
- Visible whenever a viewer is connected, without exception
- Always-on-top, not dismissable, not minimisable while the session is active
- Uses the reserved session-active color (§3)
- States what is being shared and by whom
- Annotations, freeze banners and every Phase 5-7 overlay are drawn **below** it and never cover it (§6b.2)
- Hosts the one-action controls for **Hide drawings** and **Turn off AI assistant** (§6a)
- Mobile (§6c.4): a top strip in the layout flow (never an overlay), at least 56 dp tall, never pulsing, with a 56x56 **Stop sharing**; it reads "Sharing paused" while the app is backgrounded

### Certificate mismatch
- Distinct from "host offline" — opposite user responses
- Explains that this may mean a legitimate reinstall *or* an interception attempt
- Offers "forget this host" as an explicit, deliberate action, never as a one-click dismissal

---

## 8. Accessibility floor

WCAG 2.2 AA, non-negotiable, EU-relevant for a commercial product.

- Contrast 4.5:1 body text, 3:1 large text and UI boundaries (Radix scales satisfy this by
  construction when steps are used in their intended roles)
- Full keyboard operability on desktop and web; visible focus ring everywhere
- Touch targets per §5
- Screen-reader labels on every interactive element
- Never color alone to convey state — pair with icon or text
- Respect `prefers-reduced-motion` and OS text-size settings
- Mobile (§6c.0): 56x56 dp targets, 16 sp minimum text, dynamic type to 200% without clipping, `MediaQuery.disableAnimations` respected, polite live announcements, every control labelled

---

## 9. Phase placement

| Phase | UI work |
|---|---|
| **2** (done; manual check pending) | Structural only. Split the 884-line XAML into per-mode controls. **Consolidate hardcoded colors and spacing into one `ResourceDictionary` while splitting** — provisional values, but one file to swap later instead of six to hunt through. No visual redesign: you would be polishing screens the design phase may delete. |
| **4.5** *(new, ~2–3 wk)* | **Design foundation.** Competitive teardown (TeamViewer, AnyDesk, RustDesk, TeamViewer Pilot, Vuforia Chalk, Help Lightning). Settle the provisional values in this document. Build `tokens.json` + the Style Dictionary pipeline + the Avalonia custom format. Wireframe the four core flows: pair, consent, active session, connection failure. Deliberate review of §7 as a safety control. Write `docs/DESIGN-PRINCIPLES.md`. |
| **5** | Browser expert client is the first surface built on the system. Collaboration core: annotation toolbar, host annotation overlay, freeze-frame, bookmarks and session timeline pane (§6b.1-§6b.5). Calm Helper basics needed by these may be pulled forward. |
| **6** (AI copilot) | AI copilot panel and the separate host AI consent step (§6b.6, §7). Opt-in, off by default. |
| **7** (role UX) | Role-tailored UX (Calm Helper / Pro Workbench polish, §6a), accessibility pass, field polish. Field validation: test with five non-technical users on real phones in real conditions (Nielsen: five users surface ~85% of usability problems). Sunlight, gloves, weak signal. |
| **8** (mobile) | **Explicit mobile design pass.** Phone AR assist is not the desktop UI scaled down — different user, posture, and failure modes. Material 3 `ThemeData` fed *from* tokens, not bypassed. Apple HIG + Material 3 conventions for store review. |

Phase 4.5 (design foundation) is not a numbered phase in `docs/ADR-002-ai-collaboration-and-timeline.md`; its work is folded into Phases 5 and 7, and the token pass already in `Styles/` is its first result. The original reasoning: it sits after WebRTC works and before the browser expert client, because Phase 5 is
the first genuinely new UX surface and the foundation must exist before it, not after.

---

## 10. References

| Source | Use |
|---|---|
| *Refactoring UI* (Wathan & Schoger) | Written for developers without design training. Highest-leverage single read |
| [Radix Colors](https://www.radix-ui.com/colors) | The palette. Scale composition and semantic aliasing docs |
| [Style Dictionary](https://styledictionary.com) | Token pipeline. See the built-in Flutter example |
| NN/g 10 usability heuristics | The checklist to evaluate any screen against |
| [Laws of UX](https://lawsofux.com) | Jakob's, Fitts's, Hick's |
| Apple HIG / Material Design 3 | Platform conventions for Phase 8 (mobile). Non-negotiable for store review |
| Apple HIG (AR) / Google ARCore design guidelines | Instructing phone movement, tracking-init states, graceful failure on featureless surfaces |
| WCAG 2.2 AA | Accessibility floor |
