// Development-only: the meeting view with sample people and no media, to check layouts by eye (?call in the preview URL).
import { useState } from "react";
import type { CallInfo } from "../src/api/calls";
import type { CallConnection, CallSnapshot } from "../src/media/callConnection";
import { CallView } from "../src/media/CallView";

const people = ["Minh", "Lan", "Hùng", "Thu", "Quân", "Vy"].map((name, i) => ({ id: `p${i}`, name }));

const snapshot: CallSnapshot = {
  state: "connected", participants: people, video: new Map(), audio: [], speaker: "p1", micOn: true, cameraOn: false, error: null,
  sharing: [], sharingScreen: false, sharingSound: false, onHold: false, held: [], permissions: null, mutedByOthers: false, closedReason: null,
  hands: ["p2", "p0"], reactions: [{ key: 1, participant: "p3", reaction: "applause" }], states: { p4: { mic: false, camera: false } }, spotlight: null, onScreen: null, quality: "fair", talkingWhileMuted: false, deviceProblem: null, recording: false,
};

const call: CallInfo = {
  id: "preview", conversationId: "preview", video: true, state: 1, startedBy: "me", startedAt: "", answeredAt: "", endedAt: null,
  participants: [{ userId: "me", response: 1, joinedAt: "", role: 0, displayName: "Bạn" },
    ...people.map((p, i) => ({ userId: p.id, response: 1, joinedAt: "", role: i === 0 ? 1 : 2, displayName: p.name })),
    { userId: "w1", response: 4, joinedAt: null, role: 2, displayName: "Khách chờ" }],
};

/** ?call&share: Lan shares a screen (a canvas) and I share mine too, to see the frame, the stop bar and the zoom. */
function sharedScreen(): MediaStreamTrack {
  const canvas = document.createElement("canvas");
  canvas.width = 1280;
  canvas.height = 720;
  const g = canvas.getContext("2d")!;
  g.fillStyle = "#f4f7fb";
  g.fillRect(0, 0, 1280, 720);
  g.fillStyle = "#1c2a40";
  g.font = "48px sans-serif";
  g.fillText("Kế hoạch quý I — trang 3", 80, 120);
  for (let i = 0; i < 8; i++) g.fillRect(80, 180 + i * 60, 300 + i * 90, 30);
  return canvas.captureStream(5).getVideoTracks()[0]!;
}

export function CallPreview() {
  const [spotlight, setSpotlight] = useState<string | null>(null);
  const [share] = useState(() => (new URLSearchParams(window.location.search).has("share") ? sharedScreen() : null));
  const connection = {
    // A steady level so the mic volume indicator shows (T-333).
    onMicLevel: (listener: (level: number) => void) => { listener(0.6); return () => undefined; },
    localStream: null, selfId: "me", setMic: () => undefined, setCamera: async () => undefined, setHold: () => undefined, setHand: () => undefined,
    react: () => undefined, setView: () => undefined, setSpotlight: setSpotlight, shareScreen: async () => undefined, stopSharing: async () => undefined,
  } as unknown as CallConnection;
  const shown = share ? { ...snapshot, spotlight, sharing: ["p1"], video: new Map([["screen:p1", share]]), sharingScreen: true } : { ...snapshot, spotlight };
  return <CallView snapshot={shown} connection={connection} callId="preview" call={call} role={0} permissions={31} me="me"
    onHangUp={() => undefined} />;
}
