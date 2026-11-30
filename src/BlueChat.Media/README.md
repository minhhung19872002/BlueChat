# BlueChat.Media

The SFU (spec §6.5, docs/00 D33). BCL + `BlueChat.Media.Rtp` only: no EF, no MediatR, no I/O. Sockets, DTLS and SRTP
are `BlueChat.Media.Transport`; this library decides what each receiver gets and rewrites packets in place.

| Spec §6.5 | Piece | Status |
|---|---|---|
| Forwarding: rewrite SSRC, sequence, timestamp, PictureID/TL0PICIDX on a source change | `SlotForwarder` (one per downstream slot) | done (VP8; VP9/AV1/H.264 descriptors keep their ids: lát 5) |
| Switch only at a key frame (video), at once (audio); drop late packets from before the switch | `SlotForwarder.Forward` → `Send` / `Drop` / `NeedKeyFrame` | done |
| NACK answered with RTX from a per-slot packet buffer | `PacketCache`, `Rtx.Wrap` (RFC 4588 §4) | done |
| PLI/FIR merged and rate-limited towards the sender | `KeyFrameRequests` (one per 500 ms) | done |
| Active speaker from levels, sliding window, no flapping | `ActiveSpeakers` (RFC 6464 levels, 1.5 s window, 800 ms to switch, 6-point margin) | done |
| Audio Last-N (three audio slots) | `AudioSlotAssignment` (keeps people on their slot) | done |
| Rooms: three audio slots per receiver (loudest others), one video slot per visible tile, never your own media | `Room` | done |
| Organiser controls: lock mic/camera/screen (not forwarded at all), mute, remove (`Leave`) | `Room.SetPermissions`, `ForceMute` | done |
| Call tickets signed by the API (ES256 on the BCL) | `CallTicket` | done |
| Simulcast layers, transport-cc BWE, screen-share priority | — | lát 5 (D33) |

Tests: `tests/BlueChat.Media.Tests` (synthetic packets; the browser test comes with the media node, lát 4).
