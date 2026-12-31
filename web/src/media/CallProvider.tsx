import { createContext, lazy, Suspense, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { useBrandedReactions } from "../api/brandedReactions";
import { useTranslation } from "react-i18next";
import { api } from "../api/client";
import { CallPermission, callsApi, CallResponse, CallState, callSelf, rememberCallHost, runsMeeting, type CallInfo } from "../api/calls";
import { useCallContext } from "./callContext";
import { E2eeSession, GroupKeys } from "./e2ee";
import { ApiError } from "../api/errors";
import { meetingsApi } from "../api/meetings";
import { townHallsApi } from "../api/townhalls";
import { ConsentMessage } from "./ConsentMessage";
import { onConnected, onEvent } from "../realtime/gateway";
import { CallConnection, VIDEO_TILES, type CallSnapshot } from "./callConnection";
// The call screen (and the meeting chat, notes and editor it brings) loads when a call starts, not with every page (Phase 14).
const CallView = lazy(() => import("./CallView").then((m) => ({ default: m.CallView })));
import { breakoutTarget } from "./breakoutTarget";
import { RoomCountdown } from "./RoomCountdown";
import { IncomingCall } from "./IncomingCall";
import { doNotDisturb } from "../presence/myPresence";
import { MeetingThemeHeader } from "./MeetingThemeHeader";
import { themeStyle } from "../api/meetingThemes";
import { useMeetingTheme } from "./useMeetingTheme";
import { PreJoin, type PreJoinChoice } from "./PreJoin";
import { LobbyArrivals, LobbyChat } from "./LobbyChat";
import { CALL_SURVEY_ONE_IN, CallSurvey, surveysOn } from "./CallSurvey";
import "./calls.css";
import { useActiveCall } from "./activeCall";
import { useSession } from "../store/session";
import { captureProtectionHost, inDesktopApp } from "../desktop/bridge";
import { isPopOutWindow } from "../layout/popOut";
import { useAskBeforeLeaving } from "../modules/chat/useAskBeforeLeaving";
import { voicemailApi, type VoicemailTarget } from "../api/voicemail";
import { LeaveVoicemail } from "./LeaveVoicemail";
import type { CallWatermark } from "./Watermark";

interface Ringing { call: CallInfo; callerName: string; /** Rung in a chat of several people, and its name (T-942). */ groupCall?: boolean; place?: string | null; scamSuspected?: boolean; onBehalfOf?: string | null; onBehalfOfId?: string | null }

interface CallContextValue {
  /** Starts a call in a chat, or joins the one going on there (T-130). */
  start: (conversationId: string, video: boolean) => Promise<void>;
  /** Shares my screen in a chat (T-477): the screen is chosen first (the browser asks right after the click), then a call starts by
   * voice with my microphone off, and the screen goes out once I am in. */
  startSharing: (conversationId: string) => Promise<void>;
  /** Joins a meeting through the screen before joining (T-150): devices, preview, mic and camera on or off. */
  prepare: (conversationId: string, title: string) => void;
  /** Joins a call I am already a participant of (a delegate joining, T-533). */
  joinCall: (call: CallInfo) => Promise<void>;
  /** Watches a live town hall as its audience does (T-660), from another device or tab than the one I present from. */
  previewAsAttendee: (meetingId: string) => Promise<void>;
  inCall: boolean;
  /** The chat whose call or meeting I am in now; starting or joining another puts it on hold (T-787, T-926). */
  current?: string | null;
}

const CallContext = createContext<CallContextValue>({ start: async () => undefined, startSharing: async () => undefined, prepare: () => undefined,
  joinCall: async () => undefined, previewAsAttendee: async () => undefined, inCall: false });

export function useCalls(): CallContextValue {
  return useContext(CallContext);
}


/** The name of a meeting I hold (T-926); just "meeting" until it is read, or where I may not read it. */
function HeldMeeting({ meetingId }: { meetingId: string }) {
  const { t } = useTranslation();
  const [title, setTitle] = useState<string | null>(null);
  useEffect(() => { void meetingsApi.get(meetingId).then((meeting) => setTitle(meeting.title)).catch(() => undefined); }, [meetingId]);
  return <>{title ? t("call.onHoldWith", { name: title }) : t("call.onHoldMeeting")}</>;
}

/** How long the server may still count the connection this window just closed as somebody in the call. */
const JUST_LEFT_MS = 5000;

/**
 * Calls app-wide: incoming calls ring on every open device (call.ringing) and stop when answered elsewhere or ended; one
 * active call at a time shown over the app.
 */
export function CallProvider({ me, children }: { me: string | undefined; children: ReactNode }) {
  const { t } = useTranslation();
  const [ringing, setRinging] = useState<Ringing | null>(null);
  const [active, setActive] = useState<{ call: CallInfo; connection: CallConnection; role: number | null; permissions: number; meetingId: string | null;
    speaker: string; noAudio?: boolean; preventScreenCapture?: boolean; watermark?: CallWatermark | null; viewOnly?: boolean; cartCaptions?: boolean; lobbyChat?: boolean } | null>(null);
  // A meeting that prevents screen captures (T-592): the Windows app keeps its windows out of them while I am in it.
  const protectCapture = active?.preventScreenCapture === true;
  useEffect(() => {
    if (!protectCapture) return;
    captureProtectionHost(true);
    return () => captureProtectionHost(false);
  }, [protectCapture]);
  // The organisation's branded reactions (T-341), loaded once a call is on.
  const branded = useBrandedReactions(active !== null);
  /** Waiting in a meeting's lobby (T-151) until someone lets me in. */
  const [lobby, setLobby] = useState<{ call: CallInfo; video: boolean; prepared?: PreJoinChoice } | null>(null);
  // A meeting that asks for consent before joining (T-494): its message, and how to go on once I agree.
  const [consent, setConsent] = useState<{ title: string; message: string; agree: () => void; cancel: () => void } | null>(null);
  // In this call on another device already (T-718): move it here, or keep both.
  const [otherDevice, setOtherDevice] = useState<{ choose: (device: "transfer" | "add") => void; cancel: () => void } | null>(null);
  const [preJoin, setPreJoin] = useState<{ conversationId: string; title: string } | null>(null);
  // The meeting's theme in its lobby (T-606).
  const lobbyTheme = useMeetingTheme(lobby?.call.conversationId);
  const [lobbyChat, setLobbyChat] = useState(false);
  useEffect(() => { if (!lobby) setLobbyChat(false); }, [lobby]);
  const lobbyRef = useRef(lobby);
  lobbyRef.current = lobby;
  const [snapshot, setSnapshot] = useState<CallSnapshot | null>(null);
  const [error, setError] = useState<string | null>(null);
  // A one-on-one call I placed ended unanswered (T-760): the person may take a voicemail.
  const [voicemail, setVoicemail] = useState<{ callId: string; target: VoicemailTarget } | null>(null);
  const activeRef = useRef(active);
  activeRef.current = active;
  // Several calls at once (T-785; Microsoft Support "Make multiple calls at the same time in Microsoft Teams", read 2026-12-20: "We'll place
  // your current call on hold and take you straight to your new call"; "You'll see your on-hold calls displayed on the left side of your
  // call window."): the calls I hold keep their connection; only the call in front feeds the call window.
  type Held = NonNullable<typeof active>;
  const [held, setHeld] = useState<Held[]>([]);
  // The breakout room among them belongs to a meeting (T-926): its events do not reach into the call I am in meanwhile.
  const heldRoomOf = useRef(new Map<string, string>());
  const heldRef = useRef(held);
  heldRef.current = held;
  const unsubscribeRef = useRef(new Map<string, () => void>());
  // End-to-end encrypted calls (T-790): the key session of each, and the other person's public key into it when it is known.
  const e2eeRef = useRef(new Map<string, E2eeSession>());
  // An encrypted meeting (T-791): its group key, followed as its people change.
  const groupRef = useRef(new Map<string, GroupKeys>());
  const peerKey = (call: CallInfo, session: E2eeSession) => {
    const group = groupRef.current.get(call.id);
    if (group) {
      void group.follow(call).catch(() => undefined);
      return;
    }
    const theirs = call.participants.find((p) => p.e2eeKey && p.e2eeKey !== session.publicKey)?.e2eeKey;
    if (theirs) void session.setPeer(theirs).catch(() => undefined);
  };
  // "The maximum number of calls you can put on hold is limited to three at a time, with one active." (T-788)
  const MAX_HELD = 3;
  /** Puts the call in front on hold; false when three are held already (the new call does not go ahead). */
  const holdCurrent = (): boolean => {
    const current = activeRef.current;
    if (!current) return true;
    if (heldRef.current.length >= MAX_HELD) {
      setError(t("call.tooManyHeld"));
      return false;
    }
    current.connection.setHold(true);
    void callsApi.hold(current.call.id, true).catch(() => undefined);
    unsubscribeRef.current.get(current.call.id)?.();
    // Removed from it, or it is lost, while I hold it (T-926): it leaves the list.
    unsubscribeRef.current.set(current.call.id, current.connection.subscribe((state) => { if (state.state === "closed") endHeld(current.call.id); }));
    if (breakoutOf.current) heldRoomOf.current.set(current.call.id, breakoutOf.current);
    breakoutOf.current = null;
    setRoomClosesAt(null);
    setBreakoutOffer(null);
    activeRef.current = null;
    heldRef.current = [...heldRef.current.filter((c) => c.call.id !== current.call.id), current];
    setHeld((calls) => [...calls.filter((c) => c.call.id !== current.call.id), current]);
    setActive(null);
    setSnapshot(null);
    return true;
  };
  const resumeHeld = (callId: string) => {
    const chosen = heldRef.current.find((c) => c.call.id === callId);
    if (!chosen) return;
    heldRef.current = heldRef.current.filter((c) => c.call.id !== callId);
    setHeld((calls) => calls.filter((c) => c.call.id !== callId));
    holdCurrent();
    breakoutOf.current = heldRoomOf.current.get(callId) ?? null;
    heldRoomOf.current.delete(callId);
    chosen.connection.setHold(false);
    void callsApi.hold(callId, false).catch(() => undefined);
    unsubscribeRef.current.get(callId)?.();
    unsubscribeRef.current.set(callId, chosen.connection.subscribe(setSnapshot));
    activeRef.current = chosen;
    setActive(chosen);
    // Its breakout rooms may have opened or closed while I was away.
    if (chosen.meetingId) followBreakouts(breakoutOf.current ?? chosen.meetingId);
  };
  const endHeld = (callId: string) => {
    unsubscribeRef.current.get(callId)?.();
    unsubscribeRef.current.delete(callId);
    heldRef.current.find((c) => c.call.id === callId)?.connection.leave();
    heldRef.current = heldRef.current.filter((c) => c.call.id !== callId);
    heldRoomOf.current.delete(callId);
    setHeld((calls) => calls.filter((c) => c.call.id !== callId));
  };
  // Other parts of the app learn which chat the call shows (BUG-112).
  const activeConversation = active?.call.conversationId ?? null;
  useEffect(() => {
    useActiveCall.getState().set(activeConversation);
    return () => useActiveCall.getState().set(null);
  }, [activeConversation]);
  const snapshotRef = useRef<CallSnapshot | null>(null);
  snapshotRef.current = snapshot;
  // The camera as I last had it: closing breakout rooms ends their calls before the move back arrives, and the snapshot is
  // gone by then (BUG-117).
  const cameraRef = useRef(false);
  /** Whether my camera was on in the main meeting when I went into a breakout room (T-693). */
  const cameraInMain = useRef(false);
  if (snapshot) cameraRef.current = snapshot.cameraOn;
  /** The meeting whose breakout room I went into (T-168): its events still concern me there. */
  const breakoutOf = useRef<string | null>(null);
  /** An announcement from the organiser to the breakout rooms (T-169). */
  const [notice, setNotice] = useState<string | null>(null);
  // With "Automatically move people to rooms" off (T-713): where I am asked to go, instead of being moved.
  const [breakoutOffer, setBreakoutOffer] = useState<{ target: string; meetingId: string; main: boolean } | null>(null);
  /** When the breakout room I am in closes, if the organiser set a timer (T-169). */
  const [roomClosesAt, setRoomClosesAt] = useState<string | null>(null);

  // The call being joined now: the room's changes come in quick succession and each says I am let in; one join per call,
  // or a second connection pushes out the first and its devices are closed (BUG-126).
  const joiningRef = useRef<string | null>(null);
  /** The next join starts with the microphone off (a breakout room, T-693). */
  const joinMuted = useRef(false);
  /** ...and without asking for one or playing sound: I came with "Don't use audio" and have not unmuted since (BUG-335). */
  const joinListening = useRef(false);
  /** When this window left each call. */
  const leftAt = useRef(new Map<string, number>());
  // The newest state of each room heard of: a change that comes while its ticket is fetched is not lost (BUG-128).
  const latestRef = useRef(new Map<string, CallInfo>());
  const join = useCallback(async (call: CallInfo, video: boolean, prepared?: PreJoinChoice, screen?: MediaStream, previewOf?: string) => {
    if (joiningRef.current === call.id) return;
    if (!me || activeRef.current) {
      prepared?.media.getTracks().forEach((track) => track.stop());
      screen?.getTracks().forEach((track) => track.stop());
      return;
    }
    joiningRef.current = call.id;
    try {
      await joinNow(call, video, prepared, screen, false, previewOf);
    } finally {
      joiningRef.current = null;
    }
  }, [me, t]); // eslint-disable-line react-hooks/exhaustive-deps

  async function joinNow(call: CallInfo, video: boolean, prepared?: PreJoinChoice, screen?: MediaStream, consented = false, previewOf?: string,
    device?: "transfer" | "add") {
    setError(null);
    let ticket;
    const dropScreen = () => screen?.getTracks().forEach((track) => track.stop());
    try {
      // A town hall previewed as an attendee (T-660) has its own ticket.
      ticket = previewOf ? await townHallsApi.preview(previewOf) : await callsApi.ticket(call.id, consented, device === "add");
    } catch (failure) {
      setRinging(null);
      const code = failure instanceof ApiError ? failure.code : "";
      if (code === "meeting_consent_required" && !consented) {
        // The organisation's message first; the devices stay open while I read it.
        const asked = await callsApi.consent(call.id).catch(() => null);
        setConsent({
          title: asked?.title || t("call.consentTitle"),
          message: asked?.message || t("call.consentDefault"),
          agree: () => { setConsent(null); void joinNow(call, video, prepared, screen, true); },
          cancel: () => { setConsent(null); dropScreen(); prepared?.media.getTracks().forEach((track) => track.stop()); },
        });
        return;
      }
      dropScreen();
      if (code === "call_in_lobby") {
        setLobby({ call, video, prepared }); // the devices stay open for when I am let in
        return;
      }
      prepared?.media.getTracks().forEach((track) => track.stop());
      setError(code === "call_denied" ? t("call.denied") : code === "meeting_locked" ? t("call.locked")
        : code === "meeting_lobby_closed" ? t("call.lobbyClosed") : t("call.failed"));
      return;
    }
    setLobby(null);
    // Already in on another device (T-718; Microsoft Support "Join a Microsoft Teams meeting on a second device", read 2026-12-16: "You can
    // either transfer the meeting to the second device or keep both devices in the meeting."): I choose; the devices stay open meanwhile.
    // The connection this window itself just closed (a breakout room and back, out and in again) is no other device (BUG-225).
    const justLeft = Date.now() - (leftAt.current.get(call.id) ?? -Infinity) < JUST_LEFT_MS;
    if (ticket.elsewhere && !justLeft && !device && !previewOf) {
      setRinging(null);
      setOtherDevice({
        choose: (chosen) => { setOtherDevice(null); void joinNow(call, video, prepared, screen, consented, previewOf, chosen); },
        cancel: () => { setOtherDevice(null); dropScreen(); prepared?.media.getTracks().forEach((track) => track.stop()); },
      });
      return;
    }
    // "To prevent an echo effect, Teams will automatically turn off the camera and mic on the second device before it enters the meeting."
    const added = device === "add";
    // A meeting's attendees may be without camera or microphone (meeting options, T-148): the node drops what the ticket
    // does not allow, and the buttons say so.
    const permissions = ticket.permissions ?? (CallPermission.Microphone | CallPermission.Camera | CallPermission.ScreenShare);
    const camera = video && !added && (permissions & CallPermission.Camera) !== 0;
    if (prepared && !camera) {
      // A camera chosen before joining but not allowed in this meeting is closed, not sent.
      prepared.media.getVideoTracks().forEach((track) => { track.stop(); prepared.media.removeTrack(track); });
    }
    // A lost connection comes back with a new ticket for the same call (spec 9.3 "kết nối lại").
    const connection = new CallConnection(ticket.participant, VIDEO_TILES, camera, async () => {
      const fresh = previewOf ? await townHallsApi.preview(previewOf) : await callsApi.ticket(call.id, false, added);
      return { signalUrl: fresh.signalUrl, ticket: fresh.ticket };
    });
    // The call quality report (T-242): each summary goes to the API; a lost one is not retried.
    connection.setVideoLimits(ticket.video ?? null, ticket.mediaBitRateKb ?? null);
    connection.onQuality = (summary) => void callsApi.reportQuality(call.id, summary).catch(() => undefined);
    // An end-to-end encrypted call (T-790): my key pair for it, my public key to the other person through the API, theirs when it comes.
    if (call.endToEnd) {
      const session = await E2eeSession.create(call.id);
      connection.useEndToEnd(session);
      e2eeRef.current.set(call.id, session);
      if (ticket.meetingId && me) {
        groupRef.current.set(call.id, new GroupKeys(session, me, (epoch, keys) => callsApi.setGroupKey(call.id, epoch, keys)));
      }
      void callsApi.setE2eeKey(call.id, session.publicKey).then((info) => peerKey(info, session)).catch(() => undefined);
      peerKey(latestRef.current.get(call.id) ?? call, session);
    }
    const quiet = prepared ? prepared.noAudio === true : joinListening.current;
    joinListening.current = false;
    unsubscribeRef.current.set(call.id, connection.subscribe(setSnapshot));
    setActive({ call: latestRef.current.get(call.id) ?? call, connection, role: ticket.role ?? null, permissions, meetingId: ticket.meetingId ?? null, speaker: prepared?.speaker ?? "", noAudio: quiet,
      preventScreenCapture: ticket.preventScreenCapture === true, watermark: ticket.watermark ?? null, cartCaptions: ticket.cartCaptions === true, lobbyChat: ticket.lobbyChat !== false, viewOnly: ticket.viewOnly === true });
    setRinging(null);
    try {
      await connection.join(ticket.signalUrl, ticket.ticket, prepared?.media, !quiet && (permissions & CallPermission.Microphone) !== 0);
      // Sharing from a chat (T-477) opens the call muted, as Microsoft describes it; unmuting is up to me.
      const muted = joinMuted.current;
      joinMuted.current = false;
      if ((permissions & CallPermission.Microphone) === 0 || prepared?.micOn === false || screen || muted || added) connection.setMic(false);
      // The screen chosen before the call (T-477) goes out once I am in, where sharing is allowed.
      if (screen && (permissions & CallPermission.ScreenShare) !== 0) await connection.shareScreen(screen);
      else dropScreen();
    } catch (failure) {
      dropScreen();
      connection.leave();
      setActive(null);
      setError(failure instanceof Error && failure.message === "signal_unreachable" ? t("call.unreachable") : t("call.failed"));
    }
  }

  // A call that started ringing while this tab was not connected (page just opened, network back): its one ringing event
  // is gone, so on every (re)connect the newest calls are asked for and one still ringing for me rings here.
  useEffect(() => onConnected(() => {
    if (!me) return;
    // Let in while this tab was offline: asking again either joins or keeps waiting.
    const waitingIn = lobbyRef.current;
    if (waitingIn) void join(waitingIn.call, waitingIn.video, waitingIn.prepared);
    void callsApi.history(undefined, 5).then(async (entries) => {
      const waiting = entries.find((e) => e.state === CallState.Ringing && !e.outgoing && e.myResponse === CallResponse.Pending);
      if (!waiting || activeRef.current || doNotDisturb(waiting.others[0]?.userId)) return;
      const call = await callsApi.get(waiting.callId);
      if (call.state !== CallState.Ended) {
        setRinging((current) => current ?? { call, callerName: waiting.others.map((o) => o.displayName).join(", ") });
      }
    }).catch(() => undefined);
  }), [me, join]);

  // Answered from a call notification (T-132): the app opens at /calls?answer=<call id> and joins it, by voice.
  const [answerFromLink] = useState(() => {
    const id = window.location.pathname === "/calls" ? new URLSearchParams(window.location.search).get("answer") : null;
    return id && /^[0-9a-f-]{36}$/i.test(id) ? id : null;
  });
  const answered = useRef(false);
  useEffect(() => {
    if (!answerFromLink || !me || answered.current) return;
    answered.current = true;
    window.history.replaceState(window.history.state, "", window.location.pathname);
    void callsApi.get(answerFromLink)
      .then((call) => (call.state === CallState.Ended ? setError(t("call.over")) : join(call, false)))
      .catch(() => setError(t("call.failed")));
  }, [answerFromLink, me, join, t]);

  const start = useCallback(async (conversationId: string, video: boolean, prepared?: PreJoinChoice, screen?: MediaStream) => {
    const drop = () => [prepared?.media, screen].forEach((media) => media?.getTracks().forEach((track) => track.stop()));
    // Said before the call starts, so nobody is rung for a call I cannot take (T-788).
    if (activeRef.current && activeRef.current.call.conversationId !== conversationId && heldRef.current.length >= MAX_HELD
      && !heldRef.current.some((c) => c.call.conversationId === conversationId)) {
      drop();
      setError(t("call.tooManyHeld"));
      return;
    }
    try {
      const call = await callsApi.start(conversationId, video, screen !== undefined);
      // "If you're already on a call, you can answer or start a new call anytime" (T-787): the call I am in is put on hold; a call I
      // hold in that chat is taken up again.
      if (heldRef.current.some((c) => c.call.id === call.id)) { drop(); resumeHeld(call.id); return; }
      if (activeRef.current?.call.id === call.id || (activeRef.current && !holdCurrent())) { drop(); return; }
      await join(call, video, prepared, screen);
    } catch (failure) {
      drop();
      setError(failure instanceof Error ? failure.message : t("call.failed"));
    }
  }, [join, t]); // eslint-disable-line react-hooks/exhaustive-deps

  const startSharing = useCallback(async (conversationId: string) => {
    let screen: MediaStream;
    try {
      screen = await navigator.mediaDevices.getDisplayMedia({ video: { frameRate: { ideal: 15 } }, audio: true });
    } catch {
      return; // the person closed the browser's picker: nothing starts
    }
    await start(conversationId, false, undefined, screen);
  }, [start]);

  // "Banner" for a call group (T-767): its calls show without ringing.
  const groupNotifications = useSession((state) => state.settings.callGroupNotifications);
  // The topic of a call transferred to me (T-784).
  const ringingContext = useCallContext(ringing?.call, me);
  useEffect(() => onEvent((event) => {
    const payload = event.payload as { call?: CallInfo; callerName?: string; callId?: string; hostId?: string; meId?: string; scamSuspected?: boolean; groupCall?: boolean; place?: string | null };
    // A call of another organisation (T-239): its routes go through that host, where I am `meId`.
    if (payload.hostId && payload.call) rememberCallHost(payload.call.id, payload.hostId, payload.meId);
    const self = payload.meId ?? me;
    // Not rung for it (forwarded elsewhere, T-528, or busy): no ringing; rung for someone else: says for whom.
    const mineRinging = payload.call?.participants.find((p) => p.userId === self);
    // A second call while I am in one rings too (T-774, call waiting), with the call waiting beep.
    if (event.type === "call.ringing" && payload.call && payload.call.startedBy !== self && activeRef.current?.call.id !== payload.call.id
      && (!mineRinging || mineRinging.response === CallResponse.Pending)
      // In Do not disturb only my priority contacts ring (T-891), also when added to a call or rung for someone else.
      && !doNotDisturb(payload.call.startedBy)) {
      setRinging({ call: payload.call, callerName: payload.callerName ?? "", groupCall: payload.groupCall === true, place: payload.place ?? null, scamSuspected: payload.scamSuspected === true, onBehalfOf: mineRinging?.onBehalfOfName ?? null,
        onBehalfOfId: mineRinging?.onBehalfOf ?? null });
    } else if (event.type === "recording.changed" && payload.callId && activeRef.current?.call.id === payload.callId) {
      // The recorder finished or failed (BUG-085): the room's "recording" state is read again.
      void callsApi.get(payload.callId).then((call) => setActive((current) => current?.call.id === call.id ? { ...current, call } : current))
        .catch(() => undefined);
    } else if (event.type === "call.changed" && payload.call) {
      const call = payload.call;
      latestRef.current.set(call.id, call);
      const session = e2eeRef.current.get(call.id);
      if (session) peerKey(call, session);
      // Answered (or declined) on another of my devices: this one stops ringing.
      const mine = call.participants.find((p) => p.userId === self);
      if (mine && mine.response !== CallResponse.Pending) setRinging((current) => current?.call.id === call.id ? null : current);
      // A delegate resumed my held call (T-541): it is theirs now, my leg ends.
      if (mine?.handedOverToName && activeRef.current?.call.id === call.id) {
        activeRef.current.connection.leave();
        setActive(null);
        setError(t("call.handedOver", { name: mine.handedOverToName }));
        return;
      }
      // Merged into another call (T-786): a call I hold is gone; the call I am in moves me over to that one.
      if (call.mergedInto) {
        if (heldRef.current.some((c) => c.call.id === call.id)) { endHeld(call.id); return; }
        if (activeRef.current?.call.id === call.id) {
          const target = call.mergedInto;
          activeRef.current.connection.leave();
          activeRef.current = null;
          setActive(null);
          setSnapshot(null);
          void callsApi.get(target).then((into) => join(into, false)).catch(() => setError(t("call.failed")));
          return;
        }
      }
      // Transferred to someone's voicemail (T-781): my call ends here and I leave them a message.
      if (call.voicemailFrom === self && activeRef.current?.call.id === call.id) {
        activeRef.current.connection.leave();
        setActive(null);
        void voicemailApi.target(call.id).then((target) => { if (target) setVoicemail({ callId: call.id, target }); }).catch(() => undefined);
        return;
      }
      // The room I am in: who is in and who waits in its lobby.
      setActive((current) => current?.call.id === call.id ? { ...current, call } : current);
      setHeld((calls) => calls.some((c) => c.call.id === call.id) ? calls.map((c) => c.call.id === call.id ? { ...c, call } : c) : calls);
      const waiting = lobbyRef.current;
      // I may have gone back to a held call while waiting (T-926): it is held again for the meeting I asked to join.
      if (waiting?.call.id === call.id && mine?.response === CallResponse.Admitted && (!activeRef.current || holdCurrent())) void join(waiting.call, waiting.video, waiting.prepared);
      else if (waiting?.call.id === call.id && mine?.response === CallResponse.Denied) {
        waiting.prepared?.media.getTracks().forEach((track) => track.stop());
        setLobby(null);
        setError(t("call.denied"));
      }
    } else if (event.type === "call.ended" && payload.callId) {
      latestRef.current.delete(payload.callId);
      // A call I held ended on the other side (T-785).
      if (heldRef.current.some((c) => c.call.id === payload.callId)) endHeld(payload.callId);
      setRinging((current) => current?.call.id === payload.callId ? null : current);
      setLobby((current) => current?.call.id === payload.callId ? null : current);
      if (activeRef.current?.call.id === payload.callId) {
        const ended = activeRef.current.call;
        activeRef.current.connection.leave();
        setActive(null);
        // Nobody answered the call I placed (they declined or it rang out; hanging up myself never gets here): the server says whether
        // they take voicemail.
        if (ended.startedBy === self && !ended.participants.some((p) => p.userId !== self && p.response === CallResponse.Joined)) {
          void voicemailApi.target(ended.id).then((target) => { if (target) setVoicemail({ callId: ended.id, target }); }).catch(() => undefined);
        }
      }
    }
  }), [me, join, t]);

  const leaveLobby = useCallback(() => {
    lobby?.prepared?.media.getTracks().forEach((track) => track.stop());
    if (lobby) void callsApi.decline(lobby.call.id).catch(() => undefined);
    setLobby(null);
  }, [lobby]);

  // "Rate My Call" (T-803): after one call in ten that I leave, or that ends, when my policy and settings allow.
  const [survey, setSurvey] = useState<string | null>(null);
  const surveyMode = useSession((state) => state.me?.callSurveys);
  const surveySetting = useSession((state) => state.settings.callSurveys);
  const maybeSurvey = useCallback((callId: string) => {
    if (surveysOn(surveyMode, surveySetting) && Math.floor(Math.random() * CALL_SURVEY_ONE_IN) === 0) setSurvey(callId);
  }, [surveyMode, surveySetting]);
  const hangUp = useCallback(() => {
    active?.connection.leave();
    if (active) leftAt.current.set(active.call.id, Date.now());
    if (active) maybeSurvey(active.call.id);
    if (active && !active.meetingId) void callsApi.hangUp(active.call.id).catch(() => undefined);
    setActive(null);
    setSnapshot(null);
  }, [active, maybeSurvey]);

  // Closing the page asks first while a call is on. Closed all the same, a one-on-one call ends for the other person at once, rather than
  // when the server notices that nobody is there (BUG-235); a meeting goes on without me.
  useAskBeforeLeaving(active !== null || held.length > 0);
  const open = useRef<{ call: { id: string }; meetingId?: string | null }[]>([]);
  open.current = [...(active ? [active] : []), ...held];
  useEffect(() => {
    const gone = (event: PageTransitionEvent) => {
      if (event.persisted) return;
      for (const call of open.current) if (!call.meetingId) void callsApi.hangUp(call.call.id, true).catch(() => undefined);
    };
    window.addEventListener("pagehide", gone);
    return () => window.removeEventListener("pagehide", gone);
  }, []);

  // The node closed my connection: removed from the meeting (say so), or ended / replaced (the call is over here).
  useEffect(() => {
    if (!active || snapshot?.state !== "closed") return;
    active.connection.leave();
    setActive(null);
    setSnapshot(null);
    if (snapshot.closedReason === "removed") setError(t("call.removed"));
    // My other device took the meeting over (T-718: "your first device will leave the meeting").
    else if (snapshot.closedReason === "replaced") setError(t("call.transferred"));
    // The event restarts (T-658): back to the join screen, to join again once it starts.
    else if (snapshot.closedReason === "restarting") setError(t("call.restarting"));
    else if (snapshot.closedReason === "lost") setError(t("call.lost"));
    else maybeSurvey(active.call.id); // the call ended
  }, [active, snapshot, t, maybeSurvey]);

  const prepare = useCallback((conversationId: string, title: string) => setPreJoin({ conversationId, title }), []);

  /** Leaves the call I am in and joins the one of another chat at once (a breakout room, or back to the main room). */
  const switchTo = useCallback(async (conversationId: string, parentMeeting: string | null) => {
    const current = activeRef.current;
    // Into a breakout room camera and mic go off until I turn them on (T-693; Microsoft Support "Join a breakout room in Microsoft Teams",
    // read 2026-12-15: "When you join the breakout room, your camera and mic will be turned off until you turn them on."); back in the
    // main meeting the camera is as it was.
    const intoRoom = parentMeeting !== null;
    if (intoRoom && breakoutOf.current === null) cameraInMain.current = snapshotRef.current?.cameraOn ?? cameraRef.current;
    const video = intoRoom ? false : cameraInMain.current;
    joinMuted.current = intoRoom;
    joinListening.current = current?.noAudio === true && !current.connection.localStream?.getAudioTracks().length;
    breakoutOf.current = parentMeeting;
    if (current) {
      current.connection.leave();
      leftAt.current.set(current.call.id, Date.now());
      activeRef.current = null;
      setActive(null);
      setSnapshot(null);
    }
    await start(conversationId, video);
  }, [start]);

  // Breakout rooms open, close or someone is moved (T-168–T-170): go where the meeting's state says I belong. Those who
  // run the meeting stay where they are unless the room they went into closed.
  const followBreakouts = (meetingId: string) => {
    void meetingsApi.breakouts(meetingId).then((state) => {
      const here = activeRef.current?.call.conversationId ?? null;
      // Breakout room managers stay where they are, as the organisers do (T-714).
      const runs = runsMeeting(activeRef.current?.role) || state.manages === true;
      const target = breakoutTarget(state, here, runs, breakoutOf.current === meetingId);
      setRoomClosesAt(state.rooms.find((room) => room.open && room.conversationId === target)?.closesAt ?? null);
      const main = target === state.mainConversationId;
      if (target === here) setBreakoutOffer(null);
      else if (state.autoMove === false && !runs) setBreakoutOffer({ target, meetingId, main });
      else void switchTo(target, main ? null : meetingId);
    }).catch(() => undefined);
  };
  useEffect(() => onEvent((event) => {
    if (event.type !== "meeting.breakout") return;
    const payload = event.payload as { meetingId?: string; announcement?: string | null };
    const meetingId = payload.meetingId;
    const current = activeRef.current;
    if (!meetingId || (current?.meetingId !== meetingId && breakoutOf.current !== meetingId)) return;
    if (payload.announcement) setNotice(payload.announcement);
    followBreakouts(meetingId);
  }), [switchTo]); // eslint-disable-line react-hooks/exhaustive-deps
  const joinCall = useCallback(async (call: CallInfo) => {
    if (activeRef.current && activeRef.current.call.id !== call.id && !holdCurrent()) return;
    await join(call, false);
  }, [join]); // eslint-disable-line react-hooks/exhaustive-deps
  const previewAsAttendee = useCallback(async (meetingId: string) => {
    try {
      const ticket = await townHallsApi.preview(meetingId);
      await join(await callsApi.get(ticket.callId), false, undefined, undefined, meetingId);
    } catch {
      setError(t("townHall.previewFailed"));
    }
  }, [join, t]);
  const value = useMemo(() => ({ start, startSharing, prepare, joinCall, previewAsAttendee, inCall: active !== null,
    current: active?.call.conversationId ?? null }),
    [start, startSharing, prepare, joinCall, previewAsAttendee, active]);
  return (
    <CallContext.Provider value={value}>
      {children}
      {survey && !active && <CallSurvey callId={survey} onDone={() => setSurvey(null)} />}
      {/* The desktop app rings in its main window, or on its card while that is hidden (T-945), not in a popped-out chat as well (BUG-236). */}
      {ringing && !(isPopOutWindow() && inDesktopApp()) && active?.call.id !== ringing.call.id && <IncomingCall key={ringing.call.id} callId={ringing.call.id} callerName={ringing.callerName} groupCall={ringing.groupCall === true} place={ringing.place ?? null} video={ringing.call.video}
        screenShare={ringing.call.screenShare === true} waiting={active !== null} topic={ringingContext?.topic ?? null}
        scamSuspected={ringing.scamSuspected === true} onBehalfOf={ringing.onBehalfOf ?? null}
        quiet={ringing.onBehalfOfId != null && groupNotifications?.[ringing.onBehalfOfId] === "banner"}
        // Answering a waiting call puts the one I am in on hold (T-785).
        onAccept={(video) => { if (active && !holdCurrent()) return; void join(ringing.call, video); }}
        onDecline={() => { void callsApi.decline(ringing.call.id).catch(() => undefined); setRinging(null); }}
        onReply={(text) => {
          // Decline, then say why in the chat the call came from (T-132 "reply with a message").
          const { id, conversationId } = ringing.call;
          setRinging(null);
          void callsApi.decline(id).catch(() => undefined)
            .then(() => api.sendMessage(conversationId, crypto.randomUUID(), text))
            .catch(() => setError(t("call.replyFailed")));
        }} />}
      {otherDevice && !active && <div className="bc-call-consent" role="dialog" aria-modal="true" aria-labelledby="bc-call-device-title">
        <h2 id="bc-call-device-title">{t("call.otherDeviceTitle")}</h2>
        <p className="bc-call-consent-text">{t("call.otherDeviceText")}</p>
        <div className="bc-call-controls">
          <button type="button" className="bc-call-accept" autoFocus onClick={() => otherDevice.choose("transfer")}>{t("call.transferHere")}</button>
          <button type="button" onClick={() => otherDevice.choose("add")}>{t("call.addThisDevice")}</button>
          <button type="button" onClick={otherDevice.cancel}>{t("call.consentCancel")}</button>
        </div>
      </div>}
      {consent && !active && <div className="bc-call-consent" role="dialog" aria-modal="true" aria-labelledby="bc-call-consent-title">
        <h2 id="bc-call-consent-title">{consent.title}</h2>
        <ConsentMessage text={consent.message} />
        <div className="bc-call-controls">
          <button type="button" className="bc-call-accept" autoFocus onClick={consent.agree}>{t("call.consentAgree")}</button>
          <button type="button" onClick={consent.cancel}>{t("call.consentCancel")}</button>
        </div>
      </div>}
      {lobby && !active && <section className="bc-call bc-call-lobby" aria-label={t("call.lobbyTitle")} style={themeStyle(lobbyTheme) as React.CSSProperties | undefined}>
        <MeetingThemeHeader theme={lobbyTheme} />
        <p className="bc-call-status" role="status">{t("call.lobbyTitle")}</p>
        <p>{t("call.lobbyWaiting")}</p>
        {/* The lobby chat (T-711): opens by itself when the organisers write. */}
        {lobbyChat ? <LobbyChat callId={lobby.call.id} canSend={false} />
          : <><button type="button" onClick={() => setLobbyChat(true)}>{t("call.lobbyChat")}</button>
            <LobbyArrivals callId={lobby.call.id} onArrive={() => setLobbyChat(true)} /></>}
        <div className="bc-call-controls">
          <button type="button" className="bc-call-hangup" onClick={leaveLobby}>{t("call.lobbyLeave")}</button>
        </div>
      </section>}
      {held.length > 0 && <aside className="bc-call-held" aria-label={t("call.onHoldCalls")}>
        <ul>{held.map((h) => {
          const names = h.call.participants.filter((p) => p.userId !== (callSelf(h.call.id) ?? me)).map((p) => p.displayName ?? "").filter(Boolean).join(", ");
          return <li key={h.call.id}>
            <span>{h.meetingId ? <HeldMeeting meetingId={h.meetingId} /> : t("call.onHoldWith", { name: names })}</span>
            <button type="button" className="bc-call-accept" onClick={() => resumeHeld(h.call.id)}>{t("call.resume")}</button>
            {/* "More actions > Call merge" (T-786): its people come into the call I am in. */}
            {active && !active.meetingId && !h.meetingId && <button type="button" aria-label={t("call.mergeWith", { name: names })}
              onClick={() => void callsApi.merge(active.call.id, h.call.id).then(() => endHeld(h.call.id)).catch(() => setError(t("call.mergeFailed")))}>
              {t("call.merge")}</button>}
            <button type="button" className="bc-call-decline" aria-label={h.meetingId ? t("call.leaveHeldMeeting") : t("call.endHeld", { name: names })}
              onClick={() => { if (!h.meetingId) void callsApi.hangUp(h.call.id).catch(() => undefined); endHeld(h.call.id); }}>{t(h.meetingId ? "call.leaveHeld" : "call.end")}</button>
          </li>;
        })}</ul>
      </aside>}
      {active && snapshot && snapshot.state !== "closed" && <Suspense fallback={null}><CallView snapshot={snapshot} connection={active.connection} callId={active.call.id}
        conversationId={active.call.conversationId} call={active.call} role={active.role} permissions={active.permissions} me={callSelf(active.call.id) ?? me} meetingId={active.meetingId} speaker={active.speaker} noAudio={active.noAudio} breakoutOf={breakoutOf.current}
        branded={branded} watermark={active.watermark} cartCaptions={active.cartCaptions === true} lobbyChat={active.lobbyChat !== false} viewOnly={active.viewOnly === true} onSwitch={(conversationId, parent) => void switchTo(conversationId, parent)} onHangUp={hangUp} /></Suspense>}
      {/* Over the call I am in (T-926): joining puts that one on hold, cancelling goes back to it. */}
      {preJoin && <PreJoin title={preJoin.title} conversationId={preJoin.conversationId} onCancel={() => setPreJoin(null)} onJoin={(choice) => {
        const { conversationId } = preJoin;
        setPreJoin(null);
        void start(conversationId, choice.cameraOn, choice);
      }} />}
      {active && roomClosesAt && <RoomCountdown closesAt={roomClosesAt} />}
      {breakoutOffer && <div className="bc-call-announce bc-call-breakout-offer" role="alertdialog" aria-label={t(breakoutOffer.main ? "breakout.roomClosed" : "breakout.roomOpen")}>
        <strong>{t(breakoutOffer.main ? "breakout.roomClosed" : "breakout.roomOpen")}</strong>
        <button type="button" className="bc-primary" onClick={() => { const offer = breakoutOffer; setBreakoutOffer(null);
          void switchTo(offer.target, offer.main ? null : offer.meetingId); }}>{t(breakoutOffer.main ? "breakout.backToMain" : "breakout.joinMyRoom")}</button>
        <button type="button" onClick={() => setBreakoutOffer(null)}>{t(breakoutOffer.main && !active ? "breakout.leaveMeeting" : "breakout.notNow")}</button>
      </div>}
      {notice && <div className="bc-call-announce" role="status"><strong>{t("breakout.fromOrganizer")}</strong> {notice}
        <button type="button" onClick={() => setNotice(null)}>{t("call.dismiss")}</button></div>}
      {voicemail && <LeaveVoicemail callId={voicemail.callId} target={voicemail.target} onClose={() => setVoicemail(null)}
        onTransfer={(userId) => void callsApi.direct(userId).then((chat) => start(chat.id, false)).catch(() => undefined)} />}
      {error && <div className="bc-call-error" role="alert">{error}<button type="button" onClick={() => setError(null)}>{t("call.dismiss")}</button></div>}
    </CallContext.Provider>
  );
}

