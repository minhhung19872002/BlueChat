// Development-only: the meeting view with sample people and no media, to check layouts by eye (?call in the preview URL).
import { useState } from "react";
import type { CallInfo } from "../src/api/calls";
import type { CallConnection, CallSnapshot } from "../src/media/callConnection";
import { CallView } from "../src/media/CallView";

const people = ["Minh", "Lan", "Hùng", "Thu", "Quân", "Vy"].map((name, i) => ({ id: `p${i}`, name }));

const snapshot: CallSnapshot = {
  state: "connected", participants: people, video: new Map(), audio: [], speaker: "p1", micOn: true, cameraOn: false, error: null,
  sharing: [], sharingScreen: false, sharingSound: false, onHold: false, held: [], permissions: null, mutedByOthers: false, closedReason: null,
  hands: ["p2", "p0"], reactions: [{ key: 1, participant: "p3", reaction: "applause" }], states: { p4: { mic: false, camera: false } }, spotlight: null, quality: "fair", talkingWhileMuted: false, deviceProblem: null,
};

const call: CallInfo = {
  id: "preview", conversationId: "preview", video: true, state: 1, startedBy: "me", startedAt: "", answeredAt: "", endedAt: null,
  participants: [{ userId: "me", response: 1, joinedAt: "", role: 0, displayName: "Bạn" },
    ...people.map((p, i) => ({ userId: p.id, response: 1, joinedAt: "", role: i === 0 ? 1 : 2, displayName: p.name })),
    { userId: "w1", response: 4, joinedAt: null, role: 2, displayName: "Khách chờ" }],
};

export function CallPreview() {
  const [spotlight, setSpotlight] = useState<string | null>(null);
  const connection = {
    localStream: null, selfId: "me", setMic: () => undefined, setCamera: async () => undefined, setHold: () => undefined, setHand: () => undefined,
    react: () => undefined, setView: () => undefined, setSpotlight: setSpotlight, shareScreen: async () => undefined, stopSharing: async () => undefined,
  } as unknown as CallConnection;
  return <CallView snapshot={{ ...snapshot, spotlight }} connection={connection} callId="preview" call={call} role={0} permissions={31} me="me"
    onHangUp={() => undefined} />;
}
