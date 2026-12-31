import { sessionHeaders } from "../auth/auth";
import { config } from "../config";
import { ApiError } from "./errors";
import { inDesktopApp } from "../desktop/bridge";
import { isLeaving, send } from "./leaving";

/** Call states and responses as numbered by the server (docs/00 D34). */
export const CallState = { Ringing: 0, Active: 1, Ended: 2 } as const;
export const CallResponse = { Pending: 0, Joined: 1, Declined: 2, Missed: 3, Lobby: 4, Admitted: 5, Denied: 6 } as const;
/** Roles in a meeting's room (T-152); plain calls have none. */
export const CallRole = { Organizer: 0, Presenter: 1, Attendee: 2, CoOrganizer: 3 } as const;

/** The organiser and co-organisers run the meeting (T-152). */
export function runsMeeting(role: number | null | undefined): boolean {
  return role === CallRole.Organizer || role === CallRole.CoOrganizer;
}
/** What a ticket lets me send (the media node enforces it). */
export const CallPermission = { Microphone: 1, Camera: 2, ScreenShare: 4, Moderate: 8, React: 16, Produce: 128, AudioOnly: 512, RealTimeText: 1024, Annotate: 2048, Comment: 4096, NoVideo: 16384, NoAudio: 32768, NoHand: 65536, ShareTogether: 262144 } as const;

/** Call context of a transferred call (T-784). */
export interface CallContext { topic: string; summary: string | null; from: string; fromName: string }

export interface CallInfo {
  id: string;
  conversationId: string;
  video: boolean;
  /** Started to share a screen from the chat (T-481): the others are asked to watch it. */
  screenShare?: boolean;
  state: number;
  startedBy: string;
  startedAt: string;
  answeredAt: string | null;
  endedAt: string | null;
  /** A town hall's attendee sees the stage and this count of those watching, not who they are (T-189). */
  audience?: number | null;
  /** Locked by a delegator in it (T-533): delegates may not join. */
  delegatesLocked?: boolean;
  /** Someone in it on their own line wants a tone when a delegate joins (T-534). */
  announceDelegates?: boolean;
  /** Parked (T-535): waiting for someone to pick it up with its code. */
  parked?: boolean;
  /** A one-on-one call: recorded as the calling policy says (T-637). */
  oneOnOne?: boolean;
  /** Transferred to someone's voicemail (T-781): this person leaves the call to leave the message. */
  voicemailFrom?: string | null;
  /** Call context (T-784): this person may read what the one who transferred the call told them. */
  contextFor?: string | null;
  /** "Call merge" (T-786): everyone in this call moves to that one. */
  mergedInto?: string | null;
  /** End-to-end encrypted (T-790): both people encrypt every frame with a key only they agree. */
  endToEnd?: boolean;
  /** An end-to-end encrypted meeting (T-791): the group key's generation and who made it. */
  e2eeEpoch?: number;
  e2eeLeader?: string | null;
  /** People holding the call whose calling policy turns music on hold off (T-638). */
  silentHold?: string[] | null;
  /** "Let people edit their display name" is on in this meeting (T-664). */
  namesEditable?: boolean;
  /** The organisation limits presenters (T-665): no muting or removing others; mics, cameras and hands only where attendees' view is managed. */
  presentersLimited?: boolean;
  /** The meeting is full (T-722): newcomers join view-only; its organisers and presenters see a banner. */
  atCapacity?: boolean;
  /** The timer on the meeting stage (T-746). */
  timer?: CallTimer | null;
  /** A meeting with language interpretation (T-597, T-599): its interpreters; absent or null when it has none. */
  interpreters?: { userId: string; from: string; to: string }[] | null;
  participants: { userId: string; response: number; joinedAt: string | null; role?: number | null; displayName?: string | null;
    /** An end-to-end encrypted call (T-790): this person's public key for it. */
    e2eeKey?: string | null;
    /** An end-to-end encrypted meeting (T-791): the group key wrapped for this person. */
    e2eeWrapped?: string | null;
    /** Rung for this person's one-on-one call (T-528): forwarded to me, or also ringing me. */
    onBehalfOfName?: string | null;
    /** Whose call (T-767): their call group's notification for me. */
    onBehalfOf?: string | null;
    /** Recording consent (T-768): recorded without my agreement yet (no mic, camera or sharing); my answer. */
    consentNeeded?: boolean;
    recordingConsent?: boolean | null;
    /** A delegate resumed my held call (T-541): who; my own leg ends. */
    handedOverToName?: string | null;
    /** An interpreter who switched direction (T-598): the language they interpret into now. */
    interpretingInto?: string | null;
    /** An attendee brought on screen (T-602): they speak and show their camera. */
    broughtOnScreen?: boolean;
    /** The name shown is one they gave themselves in this meeting (T-664): "(edited)" by it. */
    nameEdited?: boolean;
    /** Joined view-only after the meeting was full (T-719): left out of the People panel (T-722). */
    viewOnly?: boolean;
    /** An anonymous guest (T-178): shown as unverified. */
    guest?: boolean;
    /** Microphone or camera turned off for this person by those running the meeting (T-164). */
    micDisabled?: boolean; cameraDisabled?: boolean;
    /** Trust badge (T-329): 1 a guest account of the organisation, 2 someone from another organisation. */
    trust?: number;
    /** Someone of another organisation whose message request here looked like impersonation (T-330): "scam suspected". */
    scamSuspected?: boolean;
    /** A guest whose browser looked driven by a program (T-515): kept apart in the lobby, marked until an organiser clears it. */
    suspectedBot?: boolean }[];
  /** Being recorded now (T-174): everyone shows the banner. */
  recording?: boolean;
  /** Recorded under explicit consent (T-768): unmuting, the camera or sharing first asks. */
  consentRequired?: boolean;
}

/** What joining needs: the ticket for the media node and the node's signalling address. */
/** What a town hall's presenters send (T-670, events policy TownhallMaxResolution and HighBitrateForTownhall). */
export interface VideoLimits { maxHeight: number; highBitrate: boolean }

export interface CallTicket {
  /** The meeting has CART captions (T-793): they come as call.cart events. */
  cartCaptions?: boolean;
  /** The organisers may chat with the lobby (T-802). */
  lobbyChat?: boolean;
  callId: string;
  ticket: string;
  signalUrl: string;
  participant: string;
  expiresAt: string;
  role?: number | null;
  permissions?: number;
  /** The meeting this room belongs to (null for a plain call). */
  meetingId?: string | null;
  /** The meeting prevents screen captures (T-592): the Windows app keeps its windows out of them; elsewhere only voices come. */
  preventScreenCapture?: boolean;
  /** The meeting's watermarks (T-596): on shared content, on video, and my own address to draw. */
  watermark?: import("../media/Watermark").CallWatermark | null;
  /** A town hall's presenters' video (T-670): up to this many lines, at a higher bitrate where the events policy allows. */
  video?: VideoLimits | null;
  /** I am in this call on another device already (T-718): transfer it here, or add this device. */
  elsewhere?: boolean;
  /** The meeting was full when I came (T-719): I watch and listen only. */
  viewOnly?: boolean;
  /** My meeting policy's cap per stream I send, kbit/s (T-756). */
  mediaBitRateKb?: number | null;
}

/** Calls of another organisation I am in (an external chat or a shared channel, T-239/T-073): their routes go through that host. */
const hosts = new Map<string, { hostId: string; meId: string | undefined }>();
export function rememberCallHost(callId: string, hostId: string, meId?: string) { hosts.set(callId, { hostId, meId }); }
/** Who I am in a call of another organisation (my stand-in there). */
export const callSelf = (callId: string) => hosts.get(callId)?.meId;
const hostOf = (path: string) => { const id = /^\/api\/v1\/calls\/([0-9a-f-]{36})/i.exec(path)?.[1]; return id ? hosts.get(id)?.hostId : undefined; };

// Calls ring and run app-wide (outside the chat screen), so they call the API without the full client.
/** A message the organisers sent to the lobby (T-711). */
export interface LobbyMessage { id: string; senderId: string; senderName: string; text: string; sentAt: string }

/** What a request about a call carries: who I am, and the organisation whose call it is when that is not mine. */
export function callHeaders(path: string): Record<string, string> {
  const headers: Record<string, string> = { Accept: "application/json", "Accept-Language": document.documentElement.lang || "en" };
  Object.assign(headers, sessionHeaders());
  const host = hostOf(path);
  if (host) headers["X-BlueChat-Host"] = host;
  return headers;
}

async function request<T>(method: string, path: string, body?: unknown, keepalive = false): Promise<T> {
  const headers = callHeaders(path);
  if (body !== undefined) headers["Content-Type"] = "application/json";
  const response = await send(config().apiUrl + path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) }, keepalive || isLeaving());
  if (!response.ok) {
    const problem = await response.json().catch(() => null) as { code?: string; title?: string } | null;
    throw new ApiError(response.status, problem?.code ?? `http_${response.status}`, problem?.title ?? response.statusText);
  }
  return ((await response.json()) as { data: T }).data;
}

/** One row of the call history (T-138). */
export interface CallHistoryEntry {
  callId: string;
  conversationId: string;
  video: boolean;
  outgoing: boolean;
  myResponse: number;
  state: number;
  startedAt: string;
  durationSeconds: number | null;
  others: { userId: string; displayName: string }[];
  /** Rung for this person's call (T-531): forwarded to me, as their delegate or call group. */
  onBehalfOf?: { userId: string; displayName: string } | null;
  /** Someone rung on my behalf took my call (T-531). */
  answeredBy?: { userId: string; displayName: string } | null;
}

export interface SpeedDialEntry {
  userId: string;
  displayName: string;
}

/** A contact group (T-489): its name and its people, in my order. */
export interface ContactGroup { name: string; people: SpeedDialEntry[] }

export interface Delegator {
  userId: string;
  displayName: string;
  onCallWith?: { userId: string; displayName: string }[] | null;
  /** That call (T-533) and whether it is locked against delegates. */
  callId?: string | null;
  callLocked?: boolean;
  /** They let me change their call and delegate settings (T-540). */
  canManage?: boolean;
  /** They put that call on hold (T-541): I can resume it for them. */
  onHold?: boolean;
  /** They let me pick up their held calls (T-545). */
  canPickUpHeld?: boolean;
}

export const callsApi = {
  /** "Rate My Call" (T-803): thumbs up (5) or down (1), with optional feedback. */
  rate: (callId: string, rating: 1 | 5, comment: string | null) => request<boolean>("POST", `/api/v1/calls/${callId}/rating`, { rating, comment }),
  history: (before?: string, limit = 50) =>
    request<CallHistoryEntry[]>("GET", `/api/v1/calls?limit=${limit}${before ? `&before=${encodeURIComponent(before)}` : ""}`),
  start: (conversationId: string, video: boolean, screenShare = false) =>
    request<CallInfo>("POST", `/api/v1/chats/${conversationId}/calls`, screenShare ? { video, screenShare } : { video }),
  get: (callId: string) => request<CallInfo>("GET", `/api/v1/calls/${callId}`),
  // The Windows app says it can keep a meeting out of screen captures (T-592).
  // companion: this device joins beside my other one (T-718, "Add this device").
  ticket: (callId: string, consent = false, companion = false) => request<CallTicket>("POST", `/api/v1/calls/${callId}/ticket`,
    consent || companion || inDesktopApp() ? { ...(consent ? { consent: true } : {}), ...(companion ? { companion: true } : {}),
      ...(inDesktopApp() ? { captureProtected: true } : {}) } : undefined),
  /** Whether joining this meeting asks for consent first, and the organisation's message (T-494) and title (T-1045). */
  consent: (callId: string) => request<{ required: boolean; message: string | null; title?: string | null }>("GET", `/api/v1/calls/${callId}/consent`),
  /** Mute people (none named: everyone but me) or remove them from a meeting's room (T-164, T-165). */
  moderate: (callId: string, action: "Mute" | "Remove" | "DisableMic" | "AllowMic" | "DisableCamera" | "AllowCamera" | "BringOnScreen" | "TakeOffScreen", userIds: string[] = []) =>
    request<CallInfo>("POST", `/api/v1/calls/${callId}/moderate`, { action, userIds }),
  /** Make someone a presenter or an attendee during the meeting (T-152). */
  setRole: (callId: string, userId: string, role: number) => request<CallInfo>("PUT", `/api/v1/calls/${callId}/participants/${userId}/role`, { role }),
  /** End the meeting for everyone (T-165). */
  end: (callId: string) => request<CallInfo>("POST", `/api/v1/calls/${callId}/end`),
  /** My connection's quality over the last minute (T-242). */
  reportQuality: (callId: string, summary: import("../media/callHealth").QualitySummary) =>
    request<boolean>("POST", `/api/v1/calls/${callId}/quality`, summary),
  /** Start or stop recording the call (T-174). */
  /** `audioOnly`: "Choose what to record" (T-885). */
  setRecording: (callId: string, on: boolean, audioOnly = false) => request<CallInfo>("POST", `/api/v1/calls/${callId}/recording`, { on, audioOnly }),
  /** My answer to recording consent (T-768). */
  recordingConsent: (callId: string, consent: boolean) => request<CallInfo>("PUT", `/api/v1/calls/${callId}/recording-consent`, { consent }),
  /** Calls someone on behalf of a person who made me their delegate (T-539); a ticket follows. */
  callOnBehalf: (delegatorId: string, userId: string, video: boolean) => request<CallInfo>("POST", "/api/v1/calls/on-behalf", { delegatorId, userId, video }),
  /** "Call park" (T-535): the code that picks the call up. */
  park: (callId: string) => request<{ code: string }>("POST", `/api/v1/calls/${callId}/park`),
  /** Picks up a parked call with its code; a ticket follows (T-535). */
  pickUp: (code: string) => request<CallInfo>("POST", `/api/v1/calls/parked/${encodeURIComponent(code)}/pick-up`),
  /** Joins, as their delegate, the call someone who made me a delegate is in (T-533). */
  /** My hold, told to the API besides the node, so delegates can resume the call (T-541). */
  hold: (callId: string, on: boolean) => request<unknown>("PUT", `/api/v1/calls/${callId}/hold`, { on }),
  /** Resumes a delegator's held call: I take it over (T-541). */
  /** Calls my delegates hold for me (T-546). */
  heldForMe: () => request<{ callId: string; delegateId: string; delegateName: string; others: { userId: string; displayName: string }[] }[]>("GET", "/api/v1/calls/held-for-me"),
  delegateResume: (callId: string) => request<CallInfo>("POST", `/api/v1/calls/${callId}/delegate-resume`),
  delegateJoin: (callId: string) => request<CallInfo>("POST", `/api/v1/calls/${callId}/delegate-join`),
  /** "Lock call" (T-533): delegates may not join it. */
  /** action: 0 start (with seconds), 1 pause, 2 resume, 3 reset, 4 stop (T-746). */
  setTimer: (callId: string, action: number, seconds?: number) => request<CallInfo>("PUT", `/api/v1/calls/${callId}/timer`, { action, seconds: seconds ?? null }),
  setDelegatesLocked: (callId: string, locked: boolean) => request<CallInfo>("PUT", `/api/v1/calls/${callId}/delegates-locked`, { locked }),
  /** An interpreter switches the language they interpret into (T-598): one of their two. */
  setInterpreting: (callId: string, language: string) => request<CallInfo>("PUT", `/api/v1/calls/${callId}/interpreting`, { language }),
  /** "Make an interpreter" and "Make an attendee" (T-599), by those who run the meeting. */
  makeInterpreter: (callId: string, userId: string, from: string, to: string) =>
    request<CallInfo>("PUT", `/api/v1/calls/${callId}/participants/${userId}/interpreter`, { from, to }),
  makeAttendee: (callId: string, userId: string) => request<CallInfo>("DELETE", `/api/v1/calls/${callId}/participants/${userId}/interpreter`),
  /** A meeting's lobby (T-151): let people in (none named: everyone waiting) or turn them away. */
  lobby: (callId: string, userIds: string[], admit: boolean) => request<CallInfo>("POST", `/api/v1/calls/${callId}/lobby`, { userIds, admit }),
  /** The lobby chat (T-711): all of it for the organisers, what came while I wait for someone in the lobby. */
  lobbyMessages: (callId: string) => request<LobbyMessage[]>("GET", `/api/v1/calls/${callId}/lobby/messages`),
  sendLobbyMessage: (callId: string, text: string) => request<LobbyMessage>("POST", `/api/v1/calls/${callId}/lobby/messages`, { text }),
  /** "This is not a bot" (T-515): an organiser clears the suspected-bot mark. */
  /** "Edit display name" (T-664): my name in this meeting only; empty goes back to my own. */
  setName: (callId: string, name: string) => request<CallInfo>("PUT", `/api/v1/calls/${callId}/name`, { name }),
  notBot: (callId: string, userId: string) => request<CallInfo>("POST", `/api/v1/calls/${callId}/participants/${userId}/not-bot`),
  /** I hang up: an unanswered call stops ringing, a one-on-one call ends for both (BUG-197). */
  /** `closing`: the page is going away, the browser still sends it (BUG-235). */
  hangUp: (callId: string, closing = false) => request<CallInfo>("POST", `/api/v1/calls/${callId}/hang-up`, undefined, closing),
  decline: (callId: string) => request<CallInfo>("POST", `/api/v1/calls/${callId}/decline`),
  /** Adds someone to the call (T-134): they ring and may join. */
  invite: (callId: string, userId: string) => request<CallInfo>("POST", `/api/v1/calls/${callId}/participants`, { userId }),
  /** The people I last transferred calls to (T-836), newest first. */
  transferSuggestions: () => request<{ userId: string; displayName: string }[]>("GET", "/api/v1/calls/transfer-suggestions"),
  /** "Transfer now" (T-779): the person I am talking to rings someone else, for me. */
  transfer: (callId: string, userId: string, ringBack = false, toVoicemail = false, context?: { topic: string; summary: string }) =>
    request<CallInfo>("POST", `/api/v1/calls/${callId}/transfer`, { userId, ringBack, toVoicemail, topic: context?.topic || null, summary: context?.summary || null }),
  /** My public key for an end-to-end encrypted call (T-790). */
  setE2eeKey: (callId: string, publicKey: string) => request<CallInfo>("PUT", `/api/v1/calls/${callId}/e2ee`, { publicKey }),
  /** A new group key for an end-to-end encrypted meeting (T-791), wrapped for each of the others. */
  setGroupKey: (callId: string, epoch: number, keys: { userId: string; wrapped: string }[]) =>
    request<CallInfo>("PUT", `/api/v1/calls/${callId}/e2ee/group`, { epoch, keys }),
  /** "Remove from view" (T-788): out of my call history on all my devices. */
  removeFromHistory: (callId: string) => request<unknown>("DELETE", `/api/v1/calls/${callId}/history`),
  /** "Call merge" (T-786): brings the people of a call I hold into the call I am in. */
  merge: (callId: string, fromCallId: string) => request<CallInfo>("POST", `/api/v1/calls/${callId}/merge`, { callId: fromCallId }),
  /** What the one who transferred the call told me (T-784). */
  context: (callId: string) => request<CallContext>("GET", `/api/v1/calls/${callId}/context`),
  /** Speed dial (T-138): people to call in one click, in my order. */
  speedDial: () => request<SpeedDialEntry[]>("GET", "/api/v1/me/speed-dial"),
  setSpeedDial: (userIds: string[]) => request<SpeedDialEntry[]>("PUT", "/api/v1/me/speed-dial", { userIds }),
  /** My contact groups (T-489). */
  contactGroups: () => request<ContactGroup[]>("GET", "/api/v1/me/contact-groups"),
  /** People I take calls for as their delegate (T-530), and whom each is on a call with now (T-532). */
  delegators: () => request<Delegator[]>("GET", "/api/v1/me/delegators"),
  setContactGroups: (groups: { name: string; userIds: string[] }[]) => request<ContactGroup[]>("PUT", "/api/v1/me/contact-groups", { groups }),
  /** The one-on-one chat with someone (created on first use): a speed-dial call rings there. */
  direct: (userId: string) => request<{ id: string }>("POST", "/api/v1/chats/direct", { userId }),
  /** People of the organisation, for adding to a call. */
  people: (q: string) => request<{ userId: string; displayName: string; email: string | null }[]>("GET", `/api/v1/people?q=${encodeURIComponent(q)}`),
};

/** A meeting stage timer (T-746): set for `seconds`; running until `endsAt`, or paused with `remainingSeconds` left. */
export interface CallTimer { seconds: number; endsAt: string | null; remainingSeconds: number | null }
