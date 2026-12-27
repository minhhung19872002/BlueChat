// Development-only: the meeting view with sample people and no media, to check layouts by eye (?call in the preview URL).
import { useState } from "react";
import type { CallInfo } from "../src/api/calls";
import type { ScreenMark, CallConnection, CallSnapshot } from "../src/media/callConnection";
import { CallView } from "../src/media/CallView";

// ?call&people=49: that many people, for the bigger grids (T-978).
const names = ["Minh", "Lan", "Hùng", "Thu", "Quân", "Vy"];
const people = Array.from({ length: Number(new URLSearchParams(window.location.search).get("people") ?? names.length) },
  (_, i) => ({ id: `p${i}`, name: names[i] ?? `${names[i % names.length]} ${i + 1}` }));

const snapshot: CallSnapshot = {
  state: "connected", participants: people, video: new Map(), audio: [], speaker: "p1", micOn: true, cameraOn: false, error: null,
  sharing: [], sharingScreen: false, sharingSound: false, onHold: false, held: [], permissions: null, mutedByOthers: false, closedReason: null,
  hands: ["p2", "p0"], reactions: [{ key: 1, participant: "p3", reaction: "applause" }], states: { p4: { mic: false, camera: false } }, spotlights: [], annotation: null, marks: [], onScreen: null, quality: "fair", talkingWhileMuted: false, deviceProblem: null, recording: false,
};

const call: CallInfo = {
  id: "preview", conversationId: "preview", video: true, state: 1, startedBy: "me", startedAt: "", answeredAt: "", endedAt: null,
  participants: [{ userId: "me", response: 1, joinedAt: "", role: 0, displayName: "Bạn" },
    ...people.map((p, i) => ({ userId: p.id, response: 1, joinedAt: "", role: i === 0 ? 1 : 2, displayName: p.name })),
    { userId: "w1", response: 4, joinedAt: null, role: 2, displayName: "Khách chờ" }],
  // ?call&options&timer: the stage timer running (T-746).
  timer: new URLSearchParams(window.location.search).has("timer") ? { seconds: 300, endsAt: new Date(Date.now() + 185000).toISOString(), remainingSeconds: null } : null,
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

/** ?call&share&beside: Lan's camera (a coloured canvas) beside her shared screen (T-503). */
function camera(): MediaStreamTrack {
  const canvas = document.createElement("canvas");
  canvas.width = 640;
  canvas.height = 480;
  const g = canvas.getContext("2d")!;
  g.fillStyle = "#3d6b8f";
  g.fillRect(0, 0, 640, 480);
  g.fillStyle = "#e9c46a";
  g.beginPath();
  g.arc(320, 200, 110, 0, Math.PI * 2);
  g.fill();
  g.fillRect(170, 330, 300, 150);
  return canvas.captureStream(5).getVideoTracks()[0]!;
}

export function CallPreview() {
  const [spotlights, setSpotlights] = useState<string[]>([]);
  const [share] = useState(() => (new URLSearchParams(window.location.search).has("share") ? sharedScreen() : null));
  // ?call&share&marks: Lan lets others mark her screen (T-366); one stroke is there, mine are added.
  const marking = new URLSearchParams(window.location.search).has("marks");
  const [marks, setMarks] = useState<ScreenMark[]>(() => marking ? [{ participant: "p1", id: "m1", color: 0,
    points: [1500, 6000, 2500, 5200, 3600, 5000, 4700, 5400, 5200, 6200] }] : []);
  const connection = {
    // A steady level so the mic volume indicator shows (T-333).
    onMicLevel: (listener: (level: number) => void) => { listener(0.6); return () => undefined; },
    localStream: null, selfId: "me", setMic: () => undefined, setCamera: async () => undefined, setHold: () => undefined, setHand: () => undefined,
    react: () => undefined, setView: () => undefined, setSpotlight: (id: string, on: boolean) => setSpotlights((now) => on ? [...now, id] : now.filter((x) => x !== id)), stopSpotlights: () => setSpotlights([]), shareScreen: async () => undefined, stopSharing: async () => undefined,
    annotate: () => undefined, clearMarks: () => setMarks([]), localScreen: null,
    mark: (id: string, color: number, points: number[]) => setMarks((current) => [...current, { participant: "me", id, color, points }]),
  } as unknown as CallConnection;
  const [face] = useState(() => (new URLSearchParams(window.location.search).has("beside") ? camera() : null));
  // ?call&share&two: a second person shares at the same time (T-959).
  const two = new URLSearchParams(window.location.search).has("two");
  const shown = share ? { ...snapshot, spotlights, sharing: two ? ["p1", "p2"] : ["p1"], video: new Map([["screen:p1", share], ...(two ? [["screen:p2", share] as const] : []), ...(face ? [["p1", face] as const] : [])]),
    sharingScreen: true, annotation: marking ? "p1" : null, marks,
    states: face ? { ...snapshot.states, p1: { mic: true, camera: true, beside: true } } : snapshot.states } : { ...snapshot, spotlights };
  // ?call&options: a meeting's call, so its options open from the controls (T-374; the page routes the API).
  const meetingId = new URLSearchParams(window.location.search).has("options") ? "preview-meeting" : null;
  // "&watermark" draws the meeting watermarks (T-596) over shared content and video.
  const watermark = new URLSearchParams(window.location.search).has("watermark") ? { sharedContent: true, video: true, text: "ban@vidu.test",
    // "&watermark=centered" draws it once across the middle, as the meeting policy may say (T-759).
    ...(new URLSearchParams(window.location.search).get("watermark") === "centered" ? { sharedContentPattern: "Centered", sharedContentOpacity: 35 } : {}) } : null;
  return <CallView snapshot={shown} connection={connection} callId="preview" call={call} role={0} permissions={31} me="me" meetingId={meetingId}
    watermark={watermark} onHangUp={() => undefined} />;
}
