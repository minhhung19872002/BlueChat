# CLAUDE.md — working notes for BlueChat

Specification: `PROMPT_BlueChat_ClaudeCode.md` (authoritative; work phase by phase, section 14).
Decisions: `docs/00-quyet-dinh-ky-thuat.md`. Teams parity: `docs/doi-chieu-teams.md` (update after every feature); desktop
checklist by screen: `docs/10-checklist-doi-chieu-teams-desktop.md`.
Remote: https://github.com/minhhung19872002/BlueChat (branch `main`). Commit per phase: `phase-N: …`.

## Ground rules (from the spec)
- Own code for media protocols (SDP, STUN/ICE, TURN, SRTP, RTP/RTCP, SFU, recorder). Crypto only from .NET BCL;
  DTLS only through the OS OpenSSL 3.x (`BlueChat.Media.Dtls`). Pion/aiortc/coturn/tshark only as test references.
- No stubs, no mocks in shipped code, no TODOs. Every business table has `tenant_id`. English code/comments/commits.
- Same function as Teams, own identity: never copy Teams names, icons, sounds, colours or layout; never read Teams
  code or traffic. Teams behaviour comes only from current Microsoft docs (URL + date) or using Teams as a user.

## BlueID
- BlueID is a **separate service** (https://github.com/minhhung19872002/BlueID, contract `docs/05` **1.26**). Do **not** use
  `BlueMail.Identity`, never edit the BlueID repo (requests go to the owner, docs/00 Z1/D32).
- Integrated through `BlueID.AspNetCore` 1.26.0 (GitHub Packages, `nuget.config`, token in `GITHUB_PACKAGES_TOKEN`, never in
  the repo). Web = **BFF** (docs/00 D32): the API signs in and keeps tokens; the browser has only `__Host-bc.session`.
  Identity code: `src/BlueChat.Infrastructure/Identity/BlueId.cs`, `BlueIdSessions.cs`, `src/BlueChat.Api/Web/AuthEndpoints.cs`.
- Test issuer: `tests/BlueChat.TestSupport/TestBlueId.cs` (mints contract 1.18 tokens and runs the BFF flow).
- Token: `GITHUB_PACKAGES_TOKEN` is set at user scope; a shell started earlier may not have it — load it into the process for `dotnet restore` (never print or write it). CI secret name: `BLUEID_PACKAGES_TOKEN`.
- BlueID dev (BlueID docs/12): `https://id.blue.test:54443`, CA `BC_BLUEID_CA_FILE`; resource `https://api.chat.blue.test`.

## Teams parity (docs/00 Z9)
- Manual comparison in the **Teams desktop app** through agent-desktop, on the account the owner provided, **only in
  the chat "Just me"**. Never message, invite or open any other chat/team. Observe as a user only.
- Screenshots of the full window stay in the scratchpad and are deleted after use; images committed to the repo are
  cropped to the feature under comparison, with no names/messages/notifications of other people.
- Multi-person features: write the step-by-step script and ask the owner to play the second person.

## Phase order
- Phase 3–4 were done before BlueID with the test token issuer (owner's approval 2026-11-29/30). Phase 9 parts that need no
  SFU (chat polls, Adaptive Cards subset, website tab) go ahead too (owner's approval 2026-11-30).
- BlueID exists (2026-11-30): SFU and ticket-based signalling (Phase 6) may now use the web session.
- Phase 8 may go ahead before Phase 7 is accepted (owner's approval 2026-12-06). Phase 7's 50-person acceptance is postponed
  until a machine with enough free RAM (or several) is available (docs/00 D39).

## Sign in through BlueID dev (host processes)
- `scripts/dev-blueid.sh api|gateway|media|web` (one terminal each) on top of `scripts/dev-up.sh`; open http://localhost:5173.
  Recording (T-174) also needs `scripts/dev-blueid.sh recorder` (port 5183).
  Needs hosts `127.0.0.1 id.blue.test` and BlueID dev running; accounts in BlueID docs/12 §5 (e.g. `admin@acme.test`).
- Port 5173 is also BlueMail's Vite port: only one of them can run. Acme's language is Vietnamese (UI labels follow the tenant).
- Two-person call check there: `cd tests/phase0 && WEB_URL=http://localhost:5173 LOGIN_A=… LOGIN_B=… PASSWORD=… node web-call.mjs`.

## Dev environment (Windows)
- OpenSSL for tests on Windows: `BC_OPENSSL_DIR="C:/Program Files/Git/mingw64/bin"` (Git for Windows ships 3.2.x).
- Git Bash: prefix docker commands with container paths with `MSYS_NO_PATHCONV=1` (run-z4.sh exports it).
- Interop network `10.78.0.0/24` (BlueMail uses `10.77.0.0/24`). Probe 10.78.0.10, tools 10.78.0.20.
- `tshark` cannot judge encrypted SRTP/SRTCP bodies; only STUN/DTLS and our own packets are checked for malformation.
- Phase 6 call test: `dotnet run --project tools/CallLab` then `cd tests/phase0 && node call-browsers.mjs` (`MIX=1` mixes browsers).
  Stop it (`Get-Process CallLab | Stop-Process`) before building the solution.
- Stop host-run `DtlsProbe` before rebuilding (it locks bin/): PowerShell
  `Get-CimInstance Win32_Process | ? CommandLine -match 'DtlsProbe' | % { Stop-Process -Id $_.ProcessId -Force }`.

## Media (Phase 5)
- Libraries: Sdp, Stun, Ice, Dtls, Srtp, Rtp (protocol, no I/O) → Transport (sockets) → SFU (Phase 6). Turn is separate.
- Acceptance: `dotnet run --project tools/MediaLoopback` then `cd tests/phase0 && node loopback-browsers.mjs`
  (`ONLY=firefox:tcp REPEAT=25` to repeat one case). Node counters: `GET /node`.
- Docker Desktop's TCP port proxy occasionally drops a connect; Firefox does not retry ICE-TCP (BUG-006). Judge
  ICE-TCP flakiness against a node run directly on the host before suspecting the code.
- Independent references live in tests: libsrtp (Srtp), Pion (Rtp, Turn), coturn (Turn), browsers (Sdp, loopback).
- Media node in-process (TestServer + real WebSocket, Chromium offer from the SDP corpus): `tests/BlueChat.MediaNode.Tests`;
  API → node commands go over Valkey `bc:media:control:{node}` (docs/00 D38).
- Meeting features in real Chromium against CallLab: `dotnet run --project tools/CallLab -- --ip 127.0.0.1`, `cd web && npx vite --port 5391`,
  then `cd tests/phase0 && node web-meeting-lab.mjs` (web client from `web/preview/LabCall.tsx`; one browser and tone per person, or AEC eats the mic).
- Bigger grids (T-978): CallLab and Vite as above, then `cd tests/phase0 && SENDERS=12 node web-grid-lab.mjs` (`EDGE_URL=…` adds a view-only attendee on an edge lab).
- Music mode in a real call (T-499, T-500): CallLab and Vite as above, then `cd tests/phase0 && node web-music-lab.mjs` (Opus carries RED, so rates count double).
- My camera's touch-ups (T-989) and calls without a microphone (BUG-335): CallLab and Vite as above, then `cd tests/phase0 && node web-camera-lab.mjs`
  and `node web-nodevices-lab.mjs` (the guest page's API is answered by the script).
- Cascading (docs/00 D62): two CallLabs sharing a key — `--key <pem> --node origin` and `--key <pem> --node edge --http 5299 --udp 50020
  --tcp 50021 --origin ws://127.0.0.1:5298 --origin-node origin` — then `cd tests/phase0 && SIMULCAST=1 VIEWERS=24 node cascade-browsers.mjs`.
- Town hall scale without browsers (T-189): CallLabs as above (more edges: `--node edgeN --http 53xx --udp …`), one presenter
  `CALL=<guid> VIEWERS=1 DURATION=900000 SIMULCAST=1 node cascade-browsers.mjs`, then `dotnet run -c Release --project tools/ViewerLoad --
  --call <guid> --edges http://127.0.0.1:5299,… --viewers 300` (synthetic view-only attendees; numbers in docs/00 D62).
- Bots in the real UI (T-212): start the API with `BC_CALLBACK_ALLOW_NETWORKS=127.0.0.1/32 BC_CALLBACK_ALLOW_HTTP=true` (development only),
  then `cd tests/phase0 && NODE_EXTRA_CA_CERTS=../../.dev/blueid-dev-root.crt PASSWORD=… node accept/bots.mjs` (registers and deletes a
  BlueID app in acme; BlueID 1.36+ gives the bot its application token, R7).
- Organisation application roles (T-215): with only the API running, `cd tests/phase0 && NODE_EXTRA_CA_CERTS=../../.dev/blueid-dev-root.crt PASSWORD=… node
  accept/org-apps.mjs` (registers a BlueID app with the five roles, calls the API with its application token, deletes the app).
- Organisation tiles (P-CHAT-15): API with `BC_BLUEADMIN_URL=https://localhost:55443 BC_BLUEADMIN_RESOURCE=https://api.admin.blue.test
  BC_BLUEADMIN_CA_FILE=<BlueAdmin's Caddy root, docker cp blueadmin-caddy-1:/data/caddy/pki/authorities/local/root.crt>` plus web, BlueAdmin adds
  the tiles, then `cd tests/phase0 && TILES="…" PASSWORD=… node accept/org-tiles.mjs`. TaskStop leaves dev-blueid's Vite running: stop it by pid.
- `turnutils_uclient` picks random channel numbers 0x4000–0x7FFE: both 400 and a clean relay are correct (BUG-007).

## Load, sample data, desktop, API doc (Phase 12–14)
- Load measurements run only with `BC_LOAD=1`: `ChatLoadTests` (`LOAD_PEOPLE`, `LOAD_MESSAGES`, `LOAD_PARALLEL`; use `-c Release`) and
  `GatewayLoadTests` (`GW_CONNECTIONS`, `GW_ROUNDS`); numbers go to docs/00 D68.
- Sample data (docs/00 D70): `scripts/dev-up.sh --test --sample`; `SampleDataTests` runs it in-process.
- docs/05-api.md's endpoint list is generated: after adding or changing endpoints run `BC_WRITE_API_DOC=1 dotnet test --filter ApiDocTests`.
- Desktop app (docs/00 D69): `src/BlueChat.Desktop.Windows` (WebView2). A trial run writes HKCU\Software\Classes\bluechat, HKCU Run
  (unless desktop.json says otherwise), %APPDATA%\BlueChat and %LOCALAPPDATA%\BlueChat: remove them afterwards. The release key's
  private half is in %APPDATA%\BlueChat-release (never in the repo).
