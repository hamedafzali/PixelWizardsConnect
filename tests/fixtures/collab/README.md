# Collaboration wire vectors

One file per case: the exact `data` bytes of the message (the payload inside the `NetworkMessage`
frame), lowercase hex, no spaces, one trailing newline. All multi-byte values are little-endian; the
16-byte ids are the canonical `00112233-4455-6677-8899-aabbccddeeff` read as plain bytes
`00 11 22 ... ff`. The .NET tests (`CollaborationGoldenTests`) and the browser JS tests must both produce
and parse exactly these bytes. Layouts: `docs/PROTOCOL.md`.

| File | Message | Case |
|---|---|---|
| annotation-add-arrow-viewer | AnnotationOp 90 | add, viewer, arrow, frame 0/seq/42, color 3, width 4, points (0,0.5) (1,0.25) |
| annotation-add-text-host-pose | AnnotationOp 90 | add, host, text "Hi", frame 1/rtp/90000, identity pose + intrinsics 1,2,0.5,0.5 |
| annotation-add-laser-viewer | AnnotationOp 90 | add, viewer, laser (ephemeral bit set), frame 0/seq/7, color 5, width 6 |
| annotation-update-stroke-host | AnnotationOp 90 | update, host, 3-point stroke |
| annotation-remove | AnnotationOp 90 | remove: `[op][id]` (17 bytes) |
| annotation-clear-all | AnnotationOp 90 | clear-all: `[op]` (1 byte) |
| freeze-on-host | FreezeFrame 91 | on, frame 0/seq/42, initiator host |
| freeze-off-viewer | FreezeFrame 91 | off, zero-filled frame, initiator viewer |
| bookmark-add-viewer | BookmarkOp 100 | add, viewer, label "Bug", note "ok", UtcTicks 638000000000000000 |
| bookmark-update-unicode | BookmarkOp 100 | update, label "café" (2-byte UTF-8 e-acute), empty note |
| bookmark-remove | BookmarkOp 100 | remove: `[op][id]` |
| marker-add-host | TimelineMarker 101 | text "Repro", UtcTicks 638000000000000000 |
| marker-unicode-viewer | TimelineMarker 101 | text "café" (5 bytes UTF-8) |
| ai-consent-request-local-timeline | AiConsentRequest 110 | Timeline, local, "Ollama" |
| ai-consent-request-cloud-both | AiConsentRequest 110 | Timeline + ScreenText, cloud, "api.example.com" |
| ai-consent-decision-granted | AiConsentDecision 111 | granted, Timeline: `01 01` |
| ai-consent-decision-denied | AiConsentDecision 111 | denied, no scopes: `00 00` |
| ai-consent-revoked | AiConsentRevoked 112 | empty payload (the file holds only the newline) |
| ai-context-timeline | AiContext 113 | Timeline, seq 7, 2 redactions, two-line text |
| ai-summary-offer | AiSummaryOffer 114 | `[id][len int32]["Fixed the printer queue."]` |
| hello-4byte-no-features | Hello 70 | 4-byte Hello, Features = none |
| hello-5byte-features | Hello 70 | 5-byte Hello, Features = Annotations + Bookmarks (5) |
