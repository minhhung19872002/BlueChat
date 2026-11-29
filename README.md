# BlueChat

Enterprise chat, calls and online meetings (feature parity target: Microsoft Teams; own brand and own code).
Specification: `PROMPT_BlueChat_ClaudeCode.md`. Decisions: `docs/00-quyet-dinh-ky-thuat.md`.
Teams parity table: `docs/doi-chieu-teams.md`.

## Status

| Phase | Content | Status |
|---|---|---|
| 0 | Test infrastructure and decisions (Z1–Z9) | Z3–Z9 done; Z1 waits for the separate BlueID service; Z2 (network) not decided by the owner yet |
| 1 | Foundation | **paused until BlueID is ready (owner, 2026-11-25)**. Done and tested: Domain/Infrastructure/Application/Api, PostgreSQL schema + migration, tenant filter, hash-chained audit log, en/vi server strings, BlueID integration point (`Infrastructure/Identity/BlueId.cs`), Gateway SignalR + Valkey (2 nodes, exactly-once per session). Not committed, unfinished: web shell (`web/`), Docker Compose (`deploy/`) |
| 2 | Chat | **in progress**: the server has self, direct and group conversations (add people with history sharing, policy-gated removal, leave, rename, localised system notices), edit with versions, delete with undo, emoji reactions, personal pin/hide/mute/mark-unread, replies with live quotes, forwarding, a pinned message per chat, saved messages, read receipts, drafts, important and urgent messages (with reminders), scheduled send, rich text (TipTap/HtmlSanitizer/DOMPurify) with @mentions, SSRF-safe link previews, accent-insensitive search in a chat (text and file names, a with-files filter, marked matches), newest-first paging with change-based catch-up, people search and group management, custom sections, resumable file attachments (tus, own S3 SigV4 client), sequence- and change-based sync, idempotent messages, read position and typing events; link previews with images copied into BlueChat's own store; the web client covers these flows (multi-message forward with a note, scheduled-message edits, read-by lists, pin ordering, saved-message paging, code-language picker). Tests (2026-11-29): integration 195/195, Vitest 174/174 (all .NET test projects 634/634), Playwright 35 passed (Chromium + Firefox 1366×768, mobile 375×812), Lighthouse accessibility 100. Remaining: acceptance with real BlueID (directory, sign-in) and side-by-side checks in the Teams desktop app; owner decisions D10 and D15 in `docs/00`. |
| 3–4 | Teams/channels, activity/search/files | waiting for BlueID and Phase 2 completion |
| 5 | Media libraries: SDP, STUN/ICE-lite/ICE-TCP, DTLS-SRTP, RTP/RTCP, TURN — up to the browser loopback test | **done, ahead of Phase 1–4** with the owner's approval (2026-11-25). Chromium 159 and Firefox 159 receive their own audio/video back over UDP, ICE-TCP and across an ICE restart (docs/07). SFU and ticket-based signalling stay for Phase 6 (need BlueID) |
| 6–14 | | not started |

## Layout

- `src/BlueChat.Domain`, `src/BlueChat.Infrastructure`, `src/BlueChat.Application`, `src/BlueChat.Api` — backend (Clean Architecture + CQRS)
- `src/BlueChat.Gateway` — SignalR `/hubs/events`, delivers user events from Valkey to every open session
- `tests/BlueChat.IntegrationTests`, `tests/BlueChat.Gateway.Tests` — real PostgreSQL + Valkey (Testcontainers) and a test-only BlueID issuer (`tests/BlueChat.TestSupport`)
- `src/BlueChat.Media.Sdp` — SDP parser/writer, ICE-lite JSEP answerer
- `src/BlueChat.Media.Stun` — STUN codec
- `src/BlueChat.Media.Ice` — ICE-lite, shared-port mux, ICE-TCP framing, RFC 7983 demux
- `src/BlueChat.Media.Dtls` — DTLS-SRTP through the OS OpenSSL 3.x (P/Invoke, memory BIOs)
- `src/BlueChat.Media.Srtp` — SRTP/SRTCP (AES-GCM, AES-CM + HMAC-SHA1)
- `src/BlueChat.Media.Rtp` — RTP/RTCP, header extensions, transport-cc, VP8/VP9/H.264/AV1/Opus descriptors
- `src/BlueChat.Media.Transport` — media node sockets: one UDP + one ICE-TCP port, ICE → DTLS → SRTP per browser
- `src/BlueChat.Turn` — TURN server (RFC 8656) with allow-list relay policy
- `tools/MediaLoopback` — Phase 5 acceptance: browser gets its own streams back
- `tools/TurnRunner` — runs the TURN server for interop tests
- `tools/DtlsProbe` — Phase 0 prototype: browser ⇄ ICE-lite ⇄ OpenSSL DTLS, opens one SRTP packet with the exported keys
- `tests/BlueChat.Media.Dtls.Tests` — unit tests
- `tests/phase0` — Playwright (Chromium, Firefox) against the probe
- `tests/interop` — reference tools in Docker: Pion, aiortc, coturn, tshark, tc netem; TURN interop (`run-turn.sh`)
- `tests/BlueChat.*.Tests` — unit tests per library (vectors from RFCs, libsrtp, Pion; mutation fuzzing)

## Quick checks

```sh
dotnet test tests/BlueChat.Media.Dtls.Tests          # Windows: set BC_OPENSSL_DIR to a folder with libssl-3-x64.dll
dotnet run --project tools/DtlsProbe                  # then, in tests/phase0: npm install && npm run dtls
docker compose -f tests/interop/compose.yml up -d --build && sh tests/interop/run-z4.sh
cd web && npm test && npm run e2e && npm run build
```

To run the local Docker stack, use `sh scripts/dev-up.sh`. Without BlueID, the web deliberately presents only the
configuration notice while the API and Gateway stop with a clear missing-issuer error. `sh scripts/dev-up.sh --test`
adds the test-only issuer for container-level verification; it is not a BlueID replacement or a production setting.

For interface work while BlueID is developed separately, run `cd web && npm ci && npm run dev` and open
`http://127.0.0.1:5173/preview.html`. The chat preview uses the same workspace and composer components as the web
client, with local sample data; messages and file names are not sent to a server and disappear on reload. The preview
entry is excluded from the production build. The real chat screen reports that conversations are not available until
the chat backend is implemented; the preview does not provide an authentication bypass.

The production web build includes a PWA manifest and install icons. Chromium's installability check passes on localhost;
other deployments need HTTPS. This adds the installable shell only: offline operation and Web Push are not implemented.
