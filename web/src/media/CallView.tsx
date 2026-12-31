import { useSession } from "../store/session";
import { useRecordingConsent } from "./RecordingConsent";
import { themeStyle } from "../api/meetingThemes";
import { useMeetingTheme } from "./useMeetingTheme";
import { useMeetingLabel } from "./useMeetingLabel";
import { scopedPalette } from "../theme/tokens";
import { spatialApplies, useSpatialAudio } from "./spatialAudio";
import { readDevicePrefs, saveDevicePrefs } from "./devicePrefs";
import { ScreenMarks } from "./ScreenMarks";
import { useMirror } from "./mirror";
import { useMeetingEnd } from "./useMeetingEnd";
import { useResolvedTheme } from "../theme/systemTheme";
import type { ShownReaction } from "../api/brandedReactions";
import { useCalls } from "./CallProvider";
import { BarChartOutlined, FontSizeOutlined, SafetyCertificateOutlined, ProfileOutlined, SwapOutlined, FieldTimeOutlined, AppstoreAddOutlined, LogoutOutlined, ArrowsAltOutlined, DashboardOutlined, ShrinkOutlined, CommentOutlined, CompressOutlined, DownOutlined, ExpandOutlined, HourglassOutlined, ReloadOutlined, LockOutlined, SettingOutlined, AppstoreOutlined, AudioMutedOutlined, AudioOutlined, DesktopOutlined, ExportOutlined, LeftOutlined, LikeOutlined, PushpinOutlined, RightOutlined, StarOutlined, MessageOutlined, PauseCircleOutlined, PhoneOutlined, StopOutlined, TeamOutlined, ApartmentOutlined, FileTextOutlined, QuestionCircleOutlined, VideoCameraAddOutlined, UserAddOutlined, VideoCameraOutlined, EyeOutlined, EyeInvisibleOutlined } from "@ant-design/icons";
import { StageTimer } from "./StageTimer";
import { CallChat } from "./CallChat";
import { GuestChat } from "./GuestChat";
import { ChatBubbles } from "./ChatBubbles";
import { onEvent } from "../realtime/gateway";
import { QaPanel } from "./QaPanel";
import { BreakoutPanel } from "./BreakoutPanel";
import { CartCaptions } from "./CartCaptions";
import { BreakoutChooser, useBreakoutState } from "./BreakoutChooser";
import { MeetingAppsPanel } from "./MeetingAppsPanel";
import { MeetingNotesPanel } from "./MeetingNotesPanel";
import { CallHealthPanel } from "./CallHealthPanel";
import { MeetingOptionsDialog } from "../modules/calendar/MeetingOptionsDialog";
import { RttPanel } from "./RttPanel";
import { CommentsPanel } from "./CommentsPanel";
import { startHoldTone } from "./ringtone";
import { playChime } from "../notify/chime";
import { useEffect, useMemo, useRef, useState, useCallback, type CSSProperties, type FormEvent } from "react";
import { ApiError } from "../api/errors";
import { meetingsApi, type Meeting, type MeetingOptions } from "../api/meetings";
import { townHallsApi } from "../api/townhalls";
import { StageVideos } from "./StageVideos";
import { RewindBar, RewindPlayer, useRewind } from "./Rewind";
import { TownHallPollsPanel, useNewPollOpens, useTownHallPolls } from "./TownHallPolls";
import { CallPermission, CallResponse, CallRole, callsApi, runsMeeting, type CallInfo } from "../api/calls";
import { useCallContext } from "./callContext";
import { useTranslation } from "react-i18next";
import { BESIDE_DEFAULT, BESIDE_MAX, BESIDE_MIN, LARGE_GALLERY, LARGE_GALLERY_CAMERAS, PAGE_SIZES, REACTIONS, SPEAKER_LAYOUTS, STAGE_LAYOUTS, namedRoster, slotsFor, type BesideSide, type CallConnection, type CallSnapshot } from "./callConnection";
import { arrange, largeTiles, MAX_SPOTLIGHTS, type Layout } from "./layout";
import { gridColumns, pageSizeFor, readMaxGridSize, slotsNeeded, type MaxGridSize } from "./gridSize";
import { efficiencyOn } from "./efficiency";
import { micHost, onHost, offWhenLocked, showWindowHost } from "../desktop/bridge";
import { messageReportsApi } from "../api/messageReports";
import { ReportMessage } from "../modules/chat/ReportMessage";
import { TrustBadge } from "../modules/chat/TrustBadge";
import { MicLevel } from "./MicLevel";
import { TrackVideo } from "./TrackVideo";
import { createPortal } from "react-dom";
import { canStayOnTop, useTopWindow } from "./topWindow";
import { SharedContentWindow, canOpenSharedWindow, useSharedWindows } from "./SharedContentWindow";
import { useScreenZoom } from "./useScreenZoom";
import { Watermark, type CallWatermark } from "./Watermark";
import { choosableLanguages, INTERPRETATION_LANGUAGES, interpretingNow, languageName, voiceVolume, type MeetingInterpreter } from "./interpretation";
import { ArrangedControls } from "./ArrangedControls";
import { DeviceMenu } from "./DeviceMenu";
import { DeviceTroubles } from "./DeviceTroubles";
import { LobbyChat } from "./LobbyChat";
import { PanelSizer, usePanelWidth } from "./PanelSizer";
import { PersonFace, PersonPhoto } from "../presence/PersonPhoto";
import type { CallParticipant } from "./callConnection";

/** As long as a display name may be in a meeting (T-664). */
export const MAX_MEETING_NAME = 100;

/** Meeting type of a town hall (docs/00 D61). */
const TOWN_HALL = 5;

/** BlueChat's pictures for its reactions (Unicode emoji, drawn by the system font). */
const REACTION_GLYPH: Record<string, string> = { like: "👍", love: "❤️", applause: "👏", laugh: "😆", wow: "😮" };

/** How long the connection stays poor before the call says so (three 2-second readings). */
export const WEAK_NETWORK_MS = 6000;

/** The window's size, which the grid's page follows (T-978). */
function useWindowSize() {
  const [size, setSize] = useState(() => ({ width: window.innerWidth, height: window.innerHeight }));
  useEffect(() => {
    const measure = () => setSize({ width: window.innerWidth, height: window.innerHeight });
    window.addEventListener("resize", measure);
    return () => window.removeEventListener("resize", measure);
  }, []);
  return size;
}

/**
 * The weak network notice (T-342; Microsoft Support "What's new in Microsoft Teams", February 2026: a notification about weak
 * connectivity, with suggestions such as turning video off): shown once the quality has been poor for {@link WEAK_NETWORK_MS};
 * dismissed, it stays away until the connection is good again.
 */
function useWeakNetwork(quality: string | null) {
  const [poorSince, setPoorSince] = useState<boolean>(false);
  const [dismissed, setDismissed] = useState(false);
  useEffect(() => {
    if (quality === "good") setDismissed(false);
    if (quality !== "poor") { setPoorSince(false); return; }
    const timer = setTimeout(() => setPoorSince(true), WEAK_NETWORK_MS);
    return () => clearTimeout(timer);
  }, [quality]);
  return { shown: poorSince && !dismissed && quality === "poor", dismiss: () => setDismissed(true) };
}

/** Someone's newest reaction on their own tile, while it flies (T-379; my own on my preview, T-380); screen readers hear the flying one. */
function TileReaction({ reactions, participant, branded }: { reactions: CallSnapshot["reactions"]; participant: string; branded: ShownReaction[] }) {
  const latest = reactions.findLast((r) => r.participant === participant);
  return latest ? <span key={latest.key} className="bc-call-tile-reaction" data-testid={`tile-reaction-${participant}`} aria-hidden="true">
    {REACTION_GLYPH[latest.reaction] ?? <BrandedGlyph reaction={branded.find((b) => b.key === latest.reaction)} />}</span> : null;
}

/** A branded reaction flying over the call: its image, or a star for one this person cannot load (a guest, a deleted one). */
function BrandedGlyph({ reaction }: { reaction?: ShownReaction }) {
  return reaction ? <img className="bc-call-reaction-image" src={reaction.image} alt="" /> : <span aria-hidden="true">⭐</span>;
}

/** Raised hand: "✋ 2" (second up). */
/** Puts someone in the spotlight beside those already there, or takes them out (T-720, T-1024): on their tile and in the people list. */
function SpotlightButton({ id, name, spotlights, connection }: { id: string; name: string; spotlights: string[]; connection: Pick<CallConnection, "setSpotlight"> }) {
  const { t } = useTranslation();
  const on = spotlights.includes(id);
  const full = !on && spotlights.length >= MAX_SPOTLIGHTS;
  return <button type="button" aria-pressed={on} disabled={full} title={full ? t("call.spotlightsFull") : undefined}
    aria-label={t(on ? "call.stopSpotlight" : "call.spotlight", { name })} onClick={() => connection.setSpotlight(id, !on)}><StarOutlined aria-hidden="true" /></button>;
}

/** Where several people in the spotlight stand in the large area, for the stylesheet (T-1024). */
function largeTileStyle(count: number): Record<string, number> {
  if (count < 2) return {};
  const { across, rows, acrossTall, rowsTall } = largeTiles(count);
  return { "--bc-big-span-wide": 12 / across, "--bc-big-rows-wide": rows, "--bc-big-span-tall": 12 / acrossTall, "--bc-big-rows-tall": rowsTall };
}

function HandBadge({ order }: { order: number }) {
  const { t } = useTranslation();
  return <span className="bc-call-hand" aria-label={t("call.handOrder", { order })}>✋ {order}</span>;
}

/** Plays BlueChat's hold tone while everyone else has put me on hold (T-137). */
function HoldTone() {
  useEffect(() => startHoldTone(), []);
  return null;
}

function TrackAudio({ track, speaker = "", muted = false, volume = 1 }: { track: MediaStreamTrack; speaker?: string; muted?: boolean; volume?: number }) {
  const ref = useRef<HTMLAudioElement>(null);
  useEffect(() => {
    if (ref.current) ref.current.srcObject = new MediaStream([track]);
  }, [track]);
  // Language interpretation (T-597): each voice at its own volume.
  useEffect(() => {
    if (ref.current) ref.current.volume = volume;
  }, [volume]);
  // The speaker chosen before joining (T-150); browsers without setSinkId play on the default one.
  useEffect(() => {
    const element = ref.current as (HTMLAudioElement & { setSinkId?: (id: string) => Promise<void> }) | null;
    // "" is the system default, also when going back to it from another speaker (T-678).
    if (element?.setSinkId && (speaker || element.sinkId)) void element.setSinkId(speaker).catch(() => undefined);
  }, [speaker]);
  return <audio ref={ref} autoPlay muted={muted} />;
}

/**
 * Consult before transferring (T-838; Microsoft Support "Transfer a call in Microsoft Teams", read 2026-12-21: "When you're in a call, select
 * Consult in your call controls."; "select a suggested contact that you frequently call, or start typing the name of the person you want to
 * reach"; "When you're ready, select Start a call or Open chat."; Message Center MC1296872: "Transfer and Consult transfer are now separate
 * top-level actions in the call controls."). Start a call puts this one on hold and rings them; then Transfer from the held call.
 */
function Consult({ inCall, onClose, onCall }: { inCall: string[]; onClose: () => void; onCall: (conversationId: string) => void }) {
  const { t } = useTranslation();
  const [query, setQuery] = useState("");
  const [found, setFound] = useState<{ userId: string; displayName: string }[]>([]);
  const [suggested, setSuggested] = useState<{ userId: string; displayName: string }[]>([]);
  const [chosen, setChosen] = useState<{ userId: string; displayName: string } | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => {
    let live = true;
    void callsApi.transferSuggestions().then((people) => { if (live) setSuggested(people); }).catch(() => undefined);
    return () => { live = false; };
  }, []);
  useEffect(() => {
    if (query.trim().length < 2) { setFound([]); return; }
    let live = true;
    const timer = window.setTimeout(() => void callsApi.people(query.trim()).then((people) => { if (live) setFound(people); }).catch(() => undefined), 250);
    return () => { live = false; window.clearTimeout(timer); };
  }, [query]);
  const shown = (query.trim().length < 2 ? suggested : found).filter((p) => !inCall.includes(p.userId));
  const go = async (how: "call" | "chat") => {
    if (!chosen) return;
    setError(null);
    try {
      const chat = await callsApi.direct(chosen.userId);
      if (how === "call") onCall(chat.id);
      else window.dispatchEvent(new CustomEvent("bc:open-chat", { detail: chat.id }));
      onClose();
    } catch {
      setError(t("call.consultFailed"));
    }
  };
  return (
    <div className="bc-call-add" role="dialog" aria-label={t("call.consult")}>
      <input autoFocus aria-label={t("call.searchPeople")} placeholder={t("call.searchPeople")} value={query} onChange={(event) => setQuery(event.target.value)} />
      {query.trim().length < 2 && shown.length > 0 && <div className="bc-call-suggested">{t("call.transferSuggested")}</div>}
      <ul>
        {shown.map((p) => <li key={p.userId}>
          <span>{p.displayName}</span>
          <button type="button" aria-pressed={chosen?.userId === p.userId} onClick={() => setChosen(p)}>{t("call.consultChoose")}</button>
        </li>)}
      </ul>
      {chosen && <p>{t("call.consultWith", { name: chosen.displayName })}</p>}
      <button type="button" className="bc-primary" disabled={!chosen} onClick={() => void go("call")}>{t("call.consultCall")}</button>
      <button type="button" disabled={!chosen} onClick={() => void go("chat")}>{t("call.consultChat")}</button>
      {error && <p role="alert">{error}</p>}
      <button type="button" onClick={onClose}>{t("call.dismiss")}</button>
    </div>
  );
}

/** Adds people to the call (T-134): search the organisation, pick someone; they ring. */
function AddPeople({ callId, inCall, onClose, onTransferred }: { callId: string; inCall: string[]; onClose: () => void;
  /** Transfer instead of adding (T-779): picking someone puts the call through to them, then I hang up. */
  onTransferred?: () => void }) {
  const { t } = useTranslation();
  // "Ring back if there's no answer" (T-780).
  const [ringBack, setRingBack] = useState(false);
  // Call context for the one it goes to (T-784): a short topic and a summary.
  const [topic, setTopic] = useState("");
  const [summary, setSummary] = useState("");
  return (
    <div className="bc-call-add" role="dialog" aria-label={t(onTransferred ? "call.transfer" : "call.addPeople")}>
      <InviteSearch callId={callId} inCall={inCall} autoFocus onTransferred={onTransferred} ringBack={ringBack}
        context={topic.trim() ? { topic: topic.trim(), summary: summary.trim() } : undefined} />
      {onTransferred && <label><input type="checkbox" checked={ringBack} onChange={(event) => setRingBack(event.target.checked)} />{t("call.ringBack")}</label>}
      {onTransferred && <>
        <input aria-label={t("call.contextTopic")} placeholder={t("call.contextTopic")} maxLength={100} value={topic} onChange={(event) => setTopic(event.target.value)} />
        <textarea aria-label={t("call.contextSummary")} placeholder={t("call.contextSummary")} maxLength={1000} rows={3} disabled={!topic.trim()}
          value={summary} onChange={(event) => setSummary(event.target.value)} />
      </>}
      <button type="button" onClick={onClose}>{t("call.dismiss")}</button>
    </div>
  );
}

/**
 * Finds someone in the organisation and rings them into this call (T-134; Microsoft Support "Add someone to a call in Microsoft Teams",
 * read 2026-12-16: "select People > Participants in your call controls, then type their name or phone number in the search box.").
 */
function InviteSearch({ callId, inCall, autoFocus = false, onTransferred, ringBack = false, context }: { callId: string; inCall: string[]; autoFocus?: boolean;
  onTransferred?: () => void; ringBack?: boolean; context?: { topic: string; summary: string } }) {
  const { t } = useTranslation();
  const [query, setQuery] = useState("");
  const [found, setFound] = useState<{ userId: string; displayName: string }[]>([]);
  const [added, setAdded] = useState<string[]>([]);
  // Suggested transfer targets (T-836; MC1296872: "suggested contacts based on their transfer history, displayed as quick-select options
  // beneath the search bar"): until I type a name.
  const [suggested, setSuggested] = useState<{ userId: string; displayName: string }[]>([]);
  useEffect(() => {
    if (!onTransferred) return;
    let live = true;
    void callsApi.transferSuggestions().then((people) => { if (live) setSuggested(people); }).catch(() => undefined);
    return () => { live = false; };
  }, [onTransferred]);
  const shown = onTransferred && query.trim().length < 2 ? suggested : found;
  useEffect(() => {
    if (query.trim().length < 2) { setFound([]); return; }
    let live = true;
    const timer = window.setTimeout(() => void callsApi.people(query.trim()).then((people) => { if (live) setFound(people); }).catch(() => undefined), 250);
    return () => { live = false; window.clearTimeout(timer); };
  }, [query]);
  return (
    <>
      <input autoFocus={autoFocus} aria-label={t("call.searchPeople")} placeholder={t("call.searchPeople")} value={query} onChange={(event) => setQuery(event.target.value)} />
      {shown === suggested && suggested.length > 0 && <div className="bc-call-suggested">{t("call.transferSuggested")}</div>}
      <ul aria-label={shown === suggested && suggested.length > 0 ? t("call.transferSuggested") : undefined}>
        {shown.filter((p) => !inCall.includes(p.userId) && !inCall.includes(p.userId.replace(/-/g, ""))).map((p) => (
          <li key={p.userId}>
            <span>{p.displayName}</span>
            {onTransferred
              ? <>
                <button type="button" onClick={() => void callsApi.transfer(callId, p.userId, ringBack, false, context).then(onTransferred, () => undefined)}>{t("call.transferTo")}</button>
                {/* "Transfer to their work voicemail" (T-781). */}
                <button type="button" aria-label={t("call.transferToVoicemail", { name: p.displayName })}
                  onClick={() => void callsApi.transfer(callId, p.userId, false, true).then(onTransferred, () => undefined)}>{t("call.voicemail")}</button>
              </>
              : <button type="button" disabled={added.includes(p.userId)} onClick={() => void callsApi.invite(callId, p.userId).then(() => setAdded((a) => [...a, p.userId]))}>
                {added.includes(p.userId) ? t("call.ringing") : t("call.add")}
              </button>}
          </li>
        ))}
      </ul>
    </>
  );
}

/** People waiting in a meeting's lobby (T-151), for the organiser and presenters: let each in, turn them away, or let everyone in. */
/** Those who let people in hear BlueChat's chime when someone new starts waiting in the lobby (T-151). */
export function useLobbyChime(call: CallInfo | undefined, admits: boolean) {
  const known = useRef<Set<string> | null>(null);
  // "Requests to join" sound with calls and meeting starts (T-571).
  const callSounds = useSession((state) => state.settings.callSounds ?? true);
  const waiting = (call?.participants ?? []).filter((p) => p.response === CallResponse.Lobby).map((p) => p.userId);
  const key = waiting.join(",");
  useEffect(() => {
    const now = new Set(key ? key.split(",") : []);
    // The first look only learns who is already waiting; the sound is for newcomers.
    if (admits && callSounds && known.current && [...now].some((id) => !known.current!.has(id))) playChime();
    known.current = now;
  }, [key, admits, callSounds]);
}

/** A tone when a delegate joins (T-534), once someone in the call on their own line asked for it in Settings. */
export function useDelegateJoinTone(call: CallInfo | undefined) {
  const known = useRef<Set<string> | null>(null);
  const delegates = (call?.participants ?? []).filter((p) => p.response === CallResponse.Joined && p.onBehalfOfName).map((p) => p.userId);
  const key = delegates.join(",");
  const announce = call?.announceDelegates === true;
  useEffect(() => {
    const now = new Set(key ? key.split(",") : []);
    // As with the lobby: the first look learns who is in already; the tone is for those joining after.
    if (announce && known.current && [...now].some((id) => !known.current!.has(id))) playChime();
    known.current = now;
  }, [key, announce]);
}

/**
 * The notice also offers "View lobby" and "Mute these notifications" (T-698; Microsoft Support "Using the lobby in Microsoft Teams
 * meetings", read 2026-12-15: "select View lobby to go right to the lobby or Mute these notifications"): muted, the notice and its chime
 * stay away for the rest of this call, and the people waiting are still listed in People.
 */
function Lobby({ call, onView, onMute, chat = false }: { call: CallInfo; onView?: () => void; onMute?: () => void;
  /** I run the meeting: I write to the people waiting (T-711). */
  chat?: boolean }) {
  const { t } = useTranslation();
  const waiting = call.participants.filter((p) => p.response === CallResponse.Lobby);
  if (waiting.length === 0) return null;
  const answer = (userIds: string[], admit: boolean) => void callsApi.lobby(call.id, userIds, admit).catch(() => undefined);
  // Suspected threats wait apart, with a warning, and are let in only one by one: bots (T-515) and people suspected of posing as
  // someone else (T-517). "Let everyone in" leaves them out.
  const threat = (p: (typeof waiting)[number]) => !!p.suspectedBot || !!p.scamSuspected;
  const people = waiting.filter((p) => !threat(p));
  const bots = waiting.filter(threat);
  const row = (p: (typeof waiting)[number]) => (
    <li key={p.userId}>
      <span>{p.displayName ?? ""}</span>{p.guest && <small className="bc-call-unverified">{t("call.unverified")}</small>}
      {p.suspectedBot && <small className="bc-call-scam-badge">{t("call.suspectedBot")}</small>}
      {p.scamSuspected && <small className="bc-call-scam-badge">{t("call.scamSuspected")}</small>}
      <button type="button" onClick={() => answer([p.userId], true)} aria-label={t("call.letIn", { name: p.displayName ?? "" })}>{t("call.letInShort")}</button>
      <button type="button" onClick={() => answer([p.userId], false)} aria-label={t("call.turnAway", { name: p.displayName ?? "" })}>{t("call.turnAwayShort")}</button>
    </li>
  );
  return (
    <aside className="bc-call-lobby-list" aria-label={t("call.lobbyList", { count: waiting.length })}>
      <h2>{t("call.lobbyList", { count: waiting.length })}</h2>
      {people.length > 0 && <ul>{people.map(row)}</ul>}
      {people.length > 1 && <button type="button" onClick={() => answer([], true)}>{t("call.letEveryoneIn")}</button>}
      {(onView || onMute) && <div className="bc-call-lobby-actions">
        {onView && <button type="button" onClick={onView}>{t("call.viewLobby")}</button>}
        {onMute && <button type="button" onClick={onMute}>{t("call.muteLobby")}</button>}
      </div>}
      {bots.length > 0 && <section aria-label={t("call.suspectedThreats", { count: bots.length })}>
        <h3>{t("call.suspectedThreats", { count: bots.length })}</h3>
        <p className="bc-call-scam">{t("call.suspectedBotsHint")}</p>
        <ul>{bots.map(row)}</ul>
      </section>}
      {chat && <LobbyChat callId={call.id} canSend />}
    </aside>
  );
}

/**
 * Who is in a meeting's room (T-157) and, for moderators, what they can do to each: mute (organiser and presenters), remove,
 * and — for the organiser — make someone a presenter or an attendee (T-152, T-164, T-165). The organiser is never a target.
 */
function People({ call, me, role, inRoom, snapshot, connection, admits, managesView = false, meetingId = null, event = false, lobbyChat = true }: {
  call: CallInfo; me?: string; role: number | null; inRoom: string[]; snapshot: CallSnapshot; connection: CallConnection;
  /** The organiser's meeting policy allows lobby chat (T-802). */
  lobbyChat?: boolean;
  /** A town hall: only its organisers change roles in it (T-724). */
  event?: boolean;
  /** The meeting of this call: its organisers download the attendance list from here (T-703). */
  meetingId?: string | null;
  /** I let people in from the lobby (T-368). */
  admits: boolean;
  /** I manage what attendees see (T-602): I bring attendees on screen and take them off. */
  managesView?: boolean;
}) {
  const { t } = useTranslation();
  const moderates = runsMeeting(role) || role === CallRole.Presenter;
  const nodeId = (userId: string) => userId.replace(/-/g, "");
  // Hands first, in the order raised (T-154), then everyone else.
  // View-only attendees are not listed (T-722: "Users in the main meeting can't see the view-only attendees in the People panel.").
  const people = call.participants.filter((p) => p.response === CallResponse.Joined && !p.viewOnly && inRoom.includes(nodeId(p.userId)))
    .map((p) => ({ ...p, hand: snapshot.hands.indexOf(nodeId(p.userId)) + 1 }))
    .sort((a, b) => (a.hand || Infinity) - (b.hand || Infinity));
  const act = (promise: Promise<unknown>) => void promise.catch(() => undefined);
  const [interpreterFor, setInterpreterFor] = useState<string | null>(null);
  // "Edit display name" (T-664): my name in this meeting, typed in my own row.
  const [naming, setNaming] = useState<string | null>(null);
  const [nameError, setNameError] = useState(false);
  const saveName = async (event: FormEvent) => {
    event.preventDefault();
    if (naming === null) return;
    try { await callsApi.setName(call.id, naming.trim()); setNaming(null); setNameError(false); } catch { setNameError(true); }
  };
  // The organisation limits presenters (T-665): they neither mute nor remove others; mics, cameras and others' hands only where the
  // meeting manages what attendees see.
  const limited = role === CallRole.Presenter && !!call.presentersLimited;
  const silences = moderates && !limited;
  const controls = moderates && (!limited || managesView);
  // "a list of others invited but not currently in the meeting" (T-725; Microsoft Support "Use meeting controls in Microsoft Teams", read
  // 2026-12-16): the meeting's invitees with an account who are not in; those who run it or present ring one to ask them in.
  const [invited, setInvited] = useState<{ userId: string; name: string }[]>([]);
  const [asked, setAsked] = useState<string[]>([]);
  useEffect(() => {
    if (!meetingId) { setInvited([]); return; }
    let live = true;
    meetingsApi.get(meetingId).then((m) => {
      if (live) setInvited((m.invitees ?? []).flatMap((i) => (i.userId ? [{ userId: i.userId, name: i.displayName ?? i.email ?? "" }] : [])));
    }, () => undefined);
    return () => { live = false; };
  }, [meetingId]);
  const othersInvited = invited.filter((i) => i.userId !== me && !people.some((p) => p.userId === i.userId));
  const [attendanceFailed, setAttendanceFailed] = useState(false);
  const downloadAttendance = async () => {
    setAttendanceFailed(false);
    try {
      const { blob, name } = await meetingsApi.attendanceCsv(call.id);
      const url = URL.createObjectURL(blob);
      const link = document.createElement("a");
      link.href = url;
      link.download = name;
      link.click();
      URL.revokeObjectURL(url);
    } catch {
      setAttendanceFailed(true);
    }
  };
  const [panelWidth, setPanelWidth] = usePanelWidth();
  // "If you're an organizer or a presenter" (T-720).
  const spotlights = runsMeeting(role) || role === CallRole.Presenter;
  const roleName = (r: number | null | undefined) => t(r === CallRole.Organizer ? "call.organizer" : r === CallRole.CoOrganizer ? "call.coOrganizer"
    : r === CallRole.Presenter ? "call.presenter" : "call.attendee");
  return (
    <aside className="bc-call-people" aria-label={t("call.people")} style={{ inlineSize: `min(${panelWidth}rem, 90vw)` }}>
      {/* Resize and expand (T-755). */}
      <PanelSizer width={panelWidth} onWidth={setPanelWidth} />
      {/* With the panel open, the people waiting are listed in it (they would cover it otherwise). */}
      {admits && <Lobby call={call} chat={runsMeeting(role) && lobbyChat} />}
      <h2>{t("call.people")}</h2>
      {/* Invite from the people pane (T-134). */}
      <div className="bc-call-people-invite"><InviteSearch callId={call.id} inCall={inRoom} /></div>
      {/* "Download attendance list" during the meeting (T-703; Microsoft Support "Manage meeting attendance reports in Microsoft Teams",
          read 2026-12-16: "You can also download an attendance report during a meeting by selecting People"): the report so far, as CSV. */}
      {meetingId && runsMeeting(role) && <button type="button" onClick={() => void downloadAttendance()}>{t("call.downloadAttendance")}</button>}
      {attendanceFailed && <p role="alert">{t("attendance.downloadFailed")}</p>}
      {silences && <button type="button" onClick={() => act(callsApi.moderate(call.id, "Mute"))}>{t("call.muteEveryone")}</button>}
      {/* Microsoft Support "Raise your hand in a Teams meeting" (read 2026-12-14): presenters or organizers lower everyone's hand at once (T-377). */}
      {controls && snapshot.hands.length > 0 && <button type="button" onClick={() => connection.lowerHands()}>{t("call.lowerAllHands")}</button>}
      {/* Microsoft Support "Spotlight someone's video in Microsoft Teams meetings" (read 2026-12-28): People > More actions > "Stop all spotlights" (T-1024). */}
      {spotlights && snapshot.spotlights.length > 0 && <button type="button" onClick={() => connection.stopSpotlights()}>
        {t("call.stopAllSpotlights", { count: snapshot.spotlights.length })}</button>}
      <ul>
        {people.map((p) => {
          const name = p.displayName ?? "";
          // Nobody acts on the organiser; a presenter does not act on a co-organiser.
          const target = moderates && p.userId !== me && p.role !== CallRole.Organizer && (runsMeeting(role) || p.role !== CallRole.CoOrganizer);
          return (
            <li key={p.userId}>
              {/* Whose name is hidden here comes without one, and shows no photo either (T-968). */}
              <span><PersonFace userId={p.displayName ? p.userId : null} name={name} />{name}</span>{p.nameEdited && <small className="bc-call-edited">{t("call.nameEdited")}</small>}
              {p.guest && <small className="bc-call-unverified">{t("call.unverified")}</small>}
              {p.userId === me && call.namesEditable && naming === null && <button type="button" onClick={() => { setNaming(name); setNameError(false); }}>
                {t("call.editName")}</button>}
              {p.userId === me && naming !== null && <form className="bc-call-name-form" onSubmit={(event) => void saveName(event)}>
                <input autoFocus aria-label={t("call.nameInMeeting")} maxLength={MAX_MEETING_NAME} value={naming} onChange={(event) => setNaming(event.target.value)} />
                <button type="submit">{t("call.nameSave")}</button><button type="button" onClick={() => setNaming(null)}>{t("call.nameCancel")}</button>
                {nameError && <span role="alert">{t("call.nameFailed")}</span>}
                <small>{t("call.nameNote")}</small></form>}
              {call.interpreters?.some((i) => i.userId === p.userId) && <small className="bc-call-interpreter-badge">{t("call.interpreter")}</small>}
              {p.trust === 1 && <TrustBadge kind="guest" />}{p.trust === 2 && <TrustBadge kind="external" />}
              {p.scamSuspected && <small className="bc-call-scam-badge">{t("call.scamSuspected")}</small>}
              {p.suspectedBot && <small className="bc-call-scam-badge">{t("call.suspectedBot")}</small>}<small>{roleName(p.role)}</small>
              {p.suspectedBot && runsMeeting(role) && <button type="button" aria-label={t("call.notBotOf", { name })}
                onClick={() => act(callsApi.notBot(call.id, p.userId))}>{t("call.notBot")}</button>}
              {p.hand > 0 && <HandBadge order={p.hand} />}
              {snapshot.held.includes(nodeId(p.userId)) && <small className="bc-call-away">{t("call.awayOnHold")}</small>}
              {snapshot.states[nodeId(p.userId)]?.mic === false && <AudioMutedOutlined aria-label={t("call.micOffOf", { name })} />}
              {snapshot.states[nodeId(p.userId)]?.camera === false && <span className="bc-call-cam-off" aria-label={t("call.cameraOffOf", { name })}>
                <VideoCameraOutlined aria-hidden="true" /></span>}
              {/* From the people list too, my own video included (T-1024). */}
              {spotlights && snapshot.spotlights.includes(nodeId(p.userId)) && <small className="bc-call-away"><StarOutlined aria-hidden="true" /> {t("call.inSpotlight")}</small>}
              {spotlights && <SpotlightButton id={nodeId(p.userId)} name={name} spotlights={snapshot.spotlights} connection={connection} />}
              {p.hand > 0 && controls && p.userId !== me && <button type="button" aria-label={t("call.lowerHandOf", { name })}
                onClick={() => connection.setHand(false, nodeId(p.userId))}>{t("call.lowerHand")}</button>}
              {target && silences && <button type="button" aria-label={t("call.muteOne", { name })} onClick={() => act(callsApi.moderate(call.id, "Mute", [p.userId]))}>
                <AudioMutedOutlined aria-hidden="true" /></button>}
              {target && controls && <button type="button" aria-pressed={p.micDisabled ?? false} aria-label={t(p.micDisabled ? "call.allowMicOf" : "call.disableMicOf", { name })}
                onClick={() => act(callsApi.moderate(call.id, p.micDisabled ? "AllowMic" : "DisableMic", [p.userId]))}>
                {t(p.micDisabled ? "call.allowMic" : "call.disableMic")}</button>}
              {target && controls && <button type="button" aria-pressed={p.cameraDisabled ?? false} aria-label={t(p.cameraDisabled ? "call.allowCameraOf" : "call.disableCameraOf", { name })}
                onClick={() => act(callsApi.moderate(call.id, p.cameraDisabled ? "AllowCamera" : "DisableCamera", [p.userId]))}>
                {t(p.cameraDisabled ? "call.allowCamera" : "call.disableCamera")}</button>}
              {/* Presenters too: "Change the roles of other participants" (T-724), between presenter and attendee. */}
              {target && (runsMeeting(role) || (role === CallRole.Presenter && !event)) && !runsMeeting(p.role) && <button type="button"
                onClick={() => act(callsApi.setRole(call.id, p.userId, p.role === CallRole.Presenter ? CallRole.Attendee : CallRole.Presenter))}>
                {t(p.role === CallRole.Presenter ? "call.makeAttendee" : "call.makePresenter")}</button>}
              {/* "Make an interpreter" / "Make an attendee" (T-599): only in a meeting scheduled with interpretation. */}
              {target && runsMeeting(role) && !runsMeeting(p.role) && call.interpreters && (call.interpreters.some((i) => i.userId === p.userId)
                ? <button type="button" aria-label={t("call.stopInterpreterOf", { name })} onClick={() => act(callsApi.makeAttendee(call.id, p.userId))}>
                  {t("call.stopInterpreter")}</button>
                : <button type="button" aria-label={t("call.makeInterpreterOf", { name })} onClick={() => setInterpreterFor(p.userId)}>{t("call.makeInterpreter")}</button>)}
              {interpreterFor === p.userId && <InterpreterPicker name={name} onCancel={() => setInterpreterFor(null)}
                onConfirm={(from, to) => { setInterpreterFor(null); act(callsApi.makeInterpreter(call.id, p.userId, from, to)); }} />}
              {/* "Bring on screen" / "Take off screen" an attendee (T-602): they get mic and camera, and show to attendees. */}
              {target && managesView && (p.role ?? CallRole.Attendee) === CallRole.Attendee && <button type="button" aria-pressed={p.broughtOnScreen ?? false}
                aria-label={t(p.broughtOnScreen ? "call.takeAttendeeOffOf" : "call.bringAttendeeOnOf", { name })}
                onClick={() => {
                  act(callsApi.moderate(call.id, p.broughtOnScreen ? "TakeOffScreen" : "BringOnScreen", [p.userId]));
                  if (snapshot.onScreen !== null) {
                    const id = nodeId(p.userId);
                    connection.setOnScreen(p.broughtOnScreen ? snapshot.onScreen.filter((x) => x !== id) : [...snapshot.onScreen.filter((x) => x !== id), id].slice(-7));
                  }
                }}>{t(p.broughtOnScreen ? "call.takeAttendeeOff" : "call.bringAttendeeOn")}</button>}
              {target && silences && <button type="button" aria-label={t("call.removeOne", { name })} onClick={() => act(callsApi.moderate(call.id, "Remove", [p.userId]))}>
                {t("call.remove")}</button>}
            </li>
          );
        })}
      </ul>
      {othersInvited.length > 0 && <>
        <h3>{t("call.othersInvited", { count: othersInvited.length })}</h3>
        <ul className="bc-call-people-invited">
          {othersInvited.map((i) => <li key={i.userId}><span>{i.name}</span>
            {moderates && <button type="button" disabled={asked.includes(i.userId)}
              onClick={() => void callsApi.invite(call.id, i.userId).then(() => setAsked((a) => [...a, i.userId]), () => undefined)}>
              {t(asked.includes(i.userId) ? "call.askedToJoin" : "call.askToJoin")}</button>}</li>)}
        </ul>
      </>}
    </aside>
  );
}

/** The two languages of a new interpreter (T-599): the one spoken and the one they interpret into, then "Confirm". */
function InterpreterPicker({ name, onConfirm, onCancel }: { name: string; onConfirm: (from: string, to: string) => void; onCancel: () => void }) {
  const { t, i18n } = useTranslation();
  const [from, setFrom] = useState("en");
  const [to, setTo] = useState("vi");
  const options = INTERPRETATION_LANGUAGES.map((tag) => <option key={tag} value={tag}>{languageName(tag, i18n.language)}</option>);
  return (
    <div className="bc-call-interpreter-pick" role="group" aria-label={t("call.makeInterpreterOf", { name })}>
      <select aria-label={t("meetingOptions.interpretFrom")} value={from} onChange={(e) => setFrom(e.target.value)}>{options}</select>
      <select aria-label={t("meetingOptions.interpretTo")} value={to} onChange={(e) => setTo(e.target.value)}>{options}</select>
      <button type="button" disabled={from === to} onClick={() => onConfirm(from, to)}>{t("call.confirm")}</button>
      <button type="button" onClick={onCancel}>{t("call.cancelPick")}</button>
    </div>
  );
}

/** The call over the app (T-130, T-131): one tile per other participant, my own picture small, controls at the bottom. */
/** The shared screen's height limits with the divider (T-321), in % of the window. */
const SHARE_MIN = 25;
/** "Speaker focus" for a town hall's audience (T-502): the shared content smaller than the presenters, in % of the window. */
const SPEAKERS_SHARE = 40;
const SHARE_MAX = 85;

/** The strip of small tiles in the speaker layout (T-353; Microsoft Support "What's new in Microsoft Teams", February 2026, read
 * 2026-12-13: resize the galleries during a meeting), in rem. */
const STRIP_MIN = 5;
const STRIP_MAX = 14;
const STRIP_DEFAULT = 7.5;

/** Where the strip of small tiles goes (T-676, T-682): side only beside shared content. */
type GalleryPlace = "bottom" | "top" | "side";

/** How long the "your hand will be lowered" notice stays before it does (T-378). */
export const HAND_LOWER_MS = 5000;

/** Someone without their camera: their photo (T-968) or first letter; whose name is hidden shows no photo either. */
function CallFace({ person, name }: { person: CallParticipant | undefined; name: string }) {
  return <span className="bc-call-initials" aria-hidden="true"><PersonPhoto userId={person?.nameHidden ? null : person?.id} size={240}>{name.slice(0, 1).toUpperCase()}</PersonPhoto></span>;
}

export function CallView({ snapshot: given, connection, callId, conversationId, call, role: ticketRole = null, permissions: ticketPermissions = 7, me, meetingId = null,
  speaker: chosenSpeaker = "", noAudio: joinedWithoutAudio = false, breakoutOf = null, branded = [], watermark = null, cartCaptions = false, lobbyChat = true, viewOnly: fullMeeting = false, guestCode = null, chatHost = null, onSwitch, onHangUp }: {
  snapshot: CallSnapshot; connection: CallConnection; callId: string; conversationId?: string; call?: CallInfo; role?: number | null;
  permissions?: number; me?: string; meetingId?: string | null; speaker?: string;
  /** Joined with "Don't use audio" (T-700): the call is silent until I unmute. */
  noAudio?: boolean;
  /** In a breakout room: the meeting it belongs to (its rooms are managed from there). */
  breakoutOf?: string | null;
  /** The organisation's branded reactions (T-341), offered beside BlueChat's. */
  branded?: ShownReaction[];
  /** The meeting's watermarks (T-596). */
  watermark?: CallWatermark | null;
  /** The meeting has CART captions (T-793): "More actions > Turn on live captions" shows them. */
  cartCaptions?: boolean;
  /** The organiser's meeting policy allows lobby chat (T-802). */
  lobbyChat?: boolean;
  /** Came in after the meeting was full (T-719): watching and listening only. */
  viewOnly?: boolean;
  /** I am here without an account and the meeting's chat is open to me (T-1001): the code I joined by. */
  guestCode?: string | null;
  /** The organisation whose meeting this is, when I am in it from another one and it gives me the chat (T-1015). */
  chatHost?: string | null;
  onSwitch?: (conversationId: string, parentMeeting: string | null) => void; onHangUp: () => void;
}) {
  const { t, i18n } = useTranslation();
  // An attendee whose name the meeting hides from other attendees has none: they show as "Attendee" (T-507).
  const snapshot = useMemo(() => given.participants.some((p) => !p.name)
    ? { ...given, participants: namedRoster(given.participants, connection.selfId, t("call.hiddenAttendee")) } : given, [given, connection.selfId, t]);
  // The meeting policy's cloud recording (BUG-134): without it the start button is not offered; a running recording can still be stopped.
  const recordAllowed = useSession((state) => call?.oneOnOne && !meetingId ? state.me?.callRecording : state.me?.cloudRecording) !== false;
  const sideChats = useSession((state) => state.settings?.meetingSideChats) !== false;
  // RecordingAndTranscriptionAudioNotification (T-806): "audio notifications will be played when recording or transcription starts/stops"
  // for people whose calling policy turns it on: rising when it starts, falling when it stops; not for a recording already running as I join.
  const recordingSound = useSession((state) => state.me?.recordingAudioNotification === true);
  // A meeting's "Report a concern" (T-820): unless the organisation turned it off; it may name the others in the meeting.
  const reportMeeting = useSession((state) => state.me?.reportMeeting !== false);
  const recordingNow = !!(call?.recording || given.recording);
  const recordingBefore = useRef(recordingNow);
  useEffect(() => {
    if (recordingBefore.current === recordingNow) return;
    recordingBefore.current = recordingNow;
    if (!recordingSound) return;
    playChime(recordingNow ? "bright" : "low");
    // Then said in words (T-858; Message Center RM559609, updated 2026-12-16: "plays an audio announcement when recording or transcription
    // starts"; "improves accessibility awareness"), in my language.
    if (typeof window.speechSynthesis === "undefined") return;
    const utterance = new SpeechSynthesisUtterance(t(recordingNow ? "call.recordingAnnounceStart" : "call.recordingAnnounceStop"));
    utterance.lang = i18n.language;
    window.speechSynthesis.speak(utterance);
  }, [recordingNow, recordingSound, t, i18n.language]);
  // "Always use dark theme for calls and meetings" (T-585).
  const darkCalls = useSession((state) => state.settings?.darkCalls === true);
  const pageTheme = useResolvedTheme(useSession((state) => state.settings?.theme ?? "light"));
  const callPalette = darkCalls ? scopedPalette("dark", pageTheme) : undefined;
  // The meeting's theme (T-606): its colour on the controls, its logo in the corner.
  const meetingTheme = useMeetingTheme(conversationId);
  // The meeting's sensitivity label (T-607): "Participants from your organization see the label during the Teams meetings".
  const meetingLabel = useMeetingLabel(conversationId);
  const signLanguage = useSession((state) => state.settings?.signLanguage) === true;
  // Someone with delegates can lock a call against them joining (T-533).
  const hasDelegates = (useSession((state) => state.settings?.delegates)?.length ?? 0) > 0;
  const preferredSigners = useSession((state) => state.settings?.preferredSigners);
  const [listing, setListing] = useState(false);
  const [reacting, setReacting] = useState(false);
  // Layouts (T-159–T-163): mine only, except the spotlight the organiser sets for everyone.
  const [layout, setLayout] = useState<Layout>("grid");
  // "Focus on content" (T-683; Microsoft Support "Use video in Microsoft Teams", read 2026-12-15: "Pay close attention and eliminate
  // distractions while someone is presenting content."): the content layout with no videos, for me only.
  const [focusContent, setFocusContent] = useState(false);
  const [page, setPage] = useState(0);
  const [pinned, setPinned] = useState<string | null>(null);
  const [hideSelf, setHideSelf] = useState(false);
  const weakNetwork = useWeakNetwork(snapshot.quality);
  // Measurements stop with the connection: while it is lost the last one no longer holds (BUG-348).
  const linkQuality = snapshot.quality && snapshot.state === "reconnecting" ? "poor" : snapshot.quality;
  // The meeting's scheduled end coming up (T-352).
  const meetingEnd = useMeetingEnd(meetingId);
  const [hideCameraOff, setHideCameraOff] = useState(false);
  // Microsoft Support "Use meeting controls in Microsoft Teams" (read 2026-12-14): View can "prioritize people with video turned on" (T-376).
  const [videoFirst, setVideoFirst] = useState(() => localStorage.getItem("bc.call.videoFirst") === "on");
  const [viewing, setViewing] = useState(false);
  // Why recording did not start, when the server said no (BUG-119).
  const [recordingError, setRecordingError] = useState<string | null>(null);
  // "Specify … what you want to record", then "Confirm" (T-885; Microsoft Support "Start, stop, and find meeting recordings in Microsoft
  // Teams", read 2026-12-21): audio and video, or audio only.
  const [choosingRecord, setChoosingRecord] = useState(false);
  const [recordAudioOnly, setRecordAudioOnly] = useState(false);
  const setRecordingOn = (on: boolean, audioOnly = false) => {
    setRecordingError(null);
    void callsApi.setRecording(callId, on, audioOnly)
      .catch((error: unknown) => setRecordingError(error instanceof ApiError && error.code === "recording_disabled" ? "recording.disabled" : "recording.failed"));
  };
  // The code of the call I parked (T-535), to read out or copy to whoever picks it up.
  const [parkCode, setParkCode] = useState<string | null>(null);
  useEffect(() => { if (!call?.parked) setParkCode(null); }, [call?.parked]);
  // Zoom on the shared screen I watch (T-158); the tile scrolls to pan.
  const { zoom, attach: attachScreenScroll, zoomIn, zoomOut, fit: zoomFit, onKey: onZoomKey, atMost: zoomedMost } = useScreenZoom();
  /**
   * How tall the shared screen is, in % of the window, set with the divider under it (T-321; Microsoft Support "What's new in Microsoft
   * Teams", April 2026, read 2026-12-13: drag the divider between shared content and the video gallery). Null keeps the layout's size.
   */
  const [shareSize, setShareSize] = useState<number | null>(null);
  const [mirrored, setMirrored] = useMirror();
  const [stripSize, setStripSize] = useState(() => {
    const kept = Number(localStorage.getItem("bc.call.strip"));
    return kept >= STRIP_MIN && kept <= STRIP_MAX ? kept : STRIP_DEFAULT;
  });
  // "Show gallery at top" (T-676; Microsoft Support "Customize your meeting view in Microsoft Teams", read 2026-12-15: "Change the
  // orientation of meeting participants to the top of your screen" … "to maintain better eye contact with others while content is being
  // shared"): the strip goes above the speaker or the shared content, kept on this device.
  // Where the strip goes (T-682; Microsoft Support "Customize your meeting view", read 2026-12-15: "videos move to side or top"): under the content (BlueChat's default),
  // above it, or beside it on the right; kept on this device.
  const [galleryAt, setGalleryAt] = useState<GalleryPlace>(() => {
    const kept = localStorage.getItem("bc.call.galleryAt");
    if (kept === "top" || kept === "side") return kept;
    return localStorage.getItem("bc.call.galleryTop") === "on" ? "top" : "bottom"; // the earlier switch (T-676)
  });
  const galleryTop = galleryAt === "top";
  // "Swap content with gallery" (T-677; same page: "Select a participant's videos in gallery view to swap the content being shared
  // with a gallery" … "To bring shared content back to the center of your meeting view, select the content to swap it back in"):
  // the videos take the middle and the shared content becomes small above them, for me only, until the sharing ends.
  const [swapped, setSwapped] = useState(false);
  // The dropdowns beside Mic and Camera (T-678); the speaker chosen there plays the call from now on.
  const [deviceMenu, setDeviceMenu] = useState<"audio" | "video" | null>(null);
  // "Reframe a video" (T-679; Microsoft Support "Use video in Microsoft Teams", read 2026-12-15: "Fit to frame to see the entire video",
  // "Fill frame to see a closer, cropped view"): tiles fill their frame; these people's videos are shown whole, for me only.
  const [fitted, setFitted] = useState<ReadonlySet<string>>(new Set());
  const toggleFitted = (id: string) => setFitted((current) => {
    const next = new Set(current);
    if (!next.delete(id)) next.add(id);
    return next;
  });
  const [speaker, setSpeaker] = useState(chosenSpeaker);
  const sizeShare = (value: number) => setShareSize(Math.round(Math.min(SHARE_MAX, Math.max(SHARE_MIN, value))));
  // The strip is sized with the slider in View or by dragging its top edge (T-353), in half-rem steps, kept on this device.
  const sizeStrip = (value: number) => {
    const size = Math.min(STRIP_MAX, Math.max(STRIP_MIN, Math.round(value * 2) / 2));
    setStripSize(size);
    localStorage.setItem("bc.call.strip", String(size));
  };
  // The most people a page of the grid shows (T-375, T-978; Microsoft Support "Customize your meeting view in Microsoft Teams", read
  // 2026-12-26: "Select max gallery size and choose how many people you want to see"), kept on this device; by itself the page follows
  // the window and the number of people. A bigger page asks the node for more slots.
  const [maxGrid, setMaxGrid] = useState<MaxGridSize>(() => readMaxGridSize(localStorage.getItem("bc.call.perPage")));
  const windowSize = useWindowSize();
  // Shrunk to the corner (T-695, below): no more than its four pictures are asked for.
  const [mini, setMini] = useState(false);
  const cameraOff = useMemo(() => new Set(Object.entries(snapshot.states).filter(([, s]) => !s.camera).map(([id]) => id)), [snapshot.states]);
  // The large gallery needs ten cameras on (T-730); with fewer it shows sixteen until there are enough again. Not in an end-to-end
  // encrypted meeting.
  const largeGallery = !call?.endToEnd && snapshot.participants.filter((p) => !cameraOff.has(p.id)).length + (snapshot.cameraOn ? 1 : 0) >= LARGE_GALLERY_CAMERAS;
  // Sign language mode (T-498): my preferred signers with their camera on, the first two to join, stay on the stage.
  const signers = useMemo(() => {
    if (!signLanguage || !preferredSigners?.length) return [];
    const wanted = new Set(preferredSigners.map((id) => id.replace(/-/g, "")));
    return snapshot.participants.filter((p) => wanted.has(p.id) && !cameraOff.has(p.id)).slice(0, 2).map((p) => p.id);
  }, [signLanguage, preferredSigners, snapshot.participants, cameraOff]);
  // A town hall's view-only audience sees shared content the way a producer chose (T-502; Microsoft Support "Manage what attendees see in
  // Microsoft Teams", read 2026-12-14): the presenters emphasised (the speaker layout, the content smaller), the content larger, or the content only.
  const viewOnly = ((snapshot.permissions ?? ticketPermissions) & (CallPermission.Microphone | CallPermission.Camera | CallPermission.ScreenShare)) === 0;
  const eventLayout = viewOnly && snapshot.sharing.length > 0 ? snapshot.stageLayout ?? null : null;
  // With nothing shared, the speaker layout producers chose (T-854): Classic, one presenter at a time with the whole camera picture;
  // Dynamic, every presenter side by side, the grid growing as they are added.
  const speakerLayout = viewOnly && snapshot.sharing.length === 0 ? snapshot.speakerLayout ?? null : null;
  const shownLayout: Layout = eventLayout === "speakers" ? "speaker" : eventLayout ? "content"
    : speakerLayout === "classic" ? "speaker" : speakerLayout === "dynamic" ? "grid" : layout;
  // While two people share (T-959) I may look at one screen alone, larger and with zoom; when that one ends the other shows.
  const [soloScreen, setSoloScreen] = useState<string | null>(null);
  // Content opened in its own window (T-984) leaves this one to the people, laid out as if it were not shared; closed, it comes back here.
  const shareWindows = useSharedWindows(snapshot.sharing);
  const elsewhere = shareWindows.open.map((w) => w.sharer);
  const sharedHere = snapshot.sharing.filter((id) => !elsewhere.includes(id));
  const sharing = soloScreen !== null && sharedHere.includes(soloScreen) ? [soloScreen] : sharedHere;
  // "To pin your own video" (T-1025; Microsoft Support "Customize your meeting view in Microsoft Teams", read 2026-12-28): my video stands
  // among the tiles, first, instead of in the corner. It comes from this device: nothing is asked of the node for it.
  const pinnedMe = pinned === connection.selfId && snapshot.cameraOn && !hideSelf && !!connection.localStream;
  const others = snapshot.participants.filter((p) => !hideCameraOff || !cameraOff.has(p.id)).length + (pinnedMe ? 1 : 0);
  const pageSize = pageSizeFor({ max: maxGrid, space: mini ? { width: 0, height: 0 } : windowSize, people: others,
    large: largeGallery && (maxGrid !== "auto" || (navigator.hardwareConcurrency || 4) >= 4), alone: !mini && shownLayout === "grid" && sharing.length === 0,
    modest: efficiencyOn() });
  const slots = slotsNeeded(maxGrid, pageSize, snapshot.participants.filter((p) => !cameraOff.has(p.id)).length);
  useEffect(() => { void connection.useTiles?.(slots).catch((e: unknown) => console.warn("more video slots failed", e)); }, [connection, slots]);
  // An audience that is to see the content only (T-502) does not get the people instead when that content has its own window.
  const contentAway = eventLayout === "contentOnly" && sharing.length === 0;
  const arrangement = arrange({ participants: contentAway ? [] : [...(pinnedMe ? [connection.selfId] : []), ...snapshot.participants.map((p) => p.id)], sharing, speaker: snapshot.speaker,
    spotlights: snapshot.spotlights, pinned, hideCameraOff, videoFirst, cameraOff, layout: shownLayout, page, slots: slotsFor(pageSize) - elsewhere.length + (pinnedMe ? 1 : 0), perPage: pageSize, width: windowSize.width, signers,
    contentOnly: eventLayout === "contentOnly" || (eventLayout === null && focusContent && layout === "content"), beside: !!sharing[0] && snapshot.states[sharing[0]]?.beside === true });
  // A swap with the gallery lasts while the same screen is shared (T-677).
  const sharedOnScreen = Boolean(arrangement.screen && snapshot.video.get(`screen:${arrangement.screen}`));
  const gallerySide = galleryAt === "side" && !swapped && sharedOnScreen;
  useEffect(() => setSwapped(false), [arrangement.screen]);
  // "Turn off incoming video" (T-373; Microsoft Support "Use meeting controls in Microsoft Teams", read 2026-12-14: More actions > Turn off
  // incoming video): nobody's camera is asked for, a shared screen still is. For this meeting only.
  const [incomingOff, setIncomingOff] = useState(false);
  // With fewer slots than tiles (T-978: only cameras that are on get one) the people with a camera on are asked for first.
  const asked = arrangement.tiles.map((id, i) => ({ id, layer: arrangement.layers[i + arrangement.screens.length]! })).filter((tile) => tile.id !== connection.selfId);
  if (asked.length + arrangement.screens.length + elsewhere.length > slots) asked.sort((a, b) => Number(cameraOff.has(a.id)) - Number(cameraOff.has(b.id)));
  // One stream per shared screen, wherever it is drawn, at the full layer: a screen is sent in one size only.
  const watchedScreens = [...elsewhere, ...arrangement.screens];
  const screenLayers = [...elsewhere.map(() => 2), ...arrangement.layers.slice(0, arrangement.screens.length)];
  const viewKey = JSON.stringify(incomingOff
    ? [watchedScreens, [], screenLayers]
    : [watchedScreens, asked.map((tile) => tile.id), [...screenLayers, ...asked.map((tile) => tile.layer)]]);
  // Re-sent only when what is shown changes (the key holds the arrangement's content).
  useEffect(() => {
    const [screens, tiles, layers] = JSON.parse(viewKey) as [string[], string[], number[]];
    connection.setView({ screens, tiles, layers });
  }, [connection, viewKey]);
  const handUp = snapshot.hands.includes(connection.selfId);
  // Microsoft Support "Raise your hand in a Teams meeting" (read 2026-12-14): once I have spoken, a notice says my hand will be
  // lowered, with "Keep it raised" (T-378). Keeping it holds until the hand goes down.
  const [handKept, setHandKept] = useState(false);
  const lowering = handUp && !handKept && snapshot.spokeWithHandUp === true;
  useEffect(() => { if (!handUp) setHandKept(false); }, [handUp]);
  useEffect(() => {
    if (!lowering) return;
    const timer = setTimeout(() => connection.setHand(false), HAND_LOWER_MS);
    return () => clearTimeout(timer);
  }, [lowering, connection]);
  // Roles and rights may change during the meeting (T-152): the room's record and the node's word win over the ticket.
  const role = call?.participants.find((p) => p.userId === me)?.role ?? ticketRole;
  const permissions = snapshot.permissions ?? ticketPermissions;
  // A town hall's organisers wait in its green room with the presenters until they start it; then the attendees come in (BUG-125).
  const [greenRoom, setGreenRoom] = useState(false);
  const [startFailed, setStartFailed] = useState(false);
  const [meetingGreenRoom, setMeetingGreenRoom] = useState(false);
  // "Manage what attendees see" in a scheduled meeting (T-601): organisers bring people and content on screen as in a town hall.
  const [managedMeeting, setManagedMeeting] = useState(false);
  // A town hall has no breakout rooms (T-331).
  const [townHall, setTownHall] = useState(false);
  const organising = runsMeeting(role);
  // A town hall's producers (T-334): presenters the organiser lets start and end it.
  const [producer, setProducer] = useState(false);
  // "Manage what attendees see" (T-334): On, On with preview (my own queue, sent live together), or Off.
  const [attendeeView, setAttendeeView] = useState<"On" | "Off" | "Preview">("On");
  const [draft, setDraft] = useState<string[] | null>(null);
  // Presenters, and specific people with production control (their ticket carries the right), may produce.
  const presenting = role === CallRole.Presenter || (permissions & CallPermission.Produce) !== 0;
  useEffect(() => {
    setProducer(false);
    if (!meetingId) { setGreenRoom(false); return; }
    let live = true;
    // The audience only needs to know that it is a town hall (its polls, BUG-372; rewinding, T-1020).
    if (!organising && !presenting) {
      setGreenRoom(false);
      void meetingsApi.get(meetingId).then((m) => { if (live) setTownHall(m.type === TOWN_HALL); }).catch(() => undefined);
      return () => { live = false; };
    }
    void meetingsApi.get(meetingId).then(async (m) => {
      if (!live) return;
      setTownHall(m.type === TOWN_HALL);
      // A town hall's production control (T-334): the organisers, every presenter, or specific people.
      const options = m.type !== TOWN_HALL || me === undefined ? null : await meetingsApi.options(meetingId).catch(() => null);
      if (live) setAttendeeView(options?.attendeeView ?? "On");
      const produces = organising || (!!options && me !== undefined && (options.productionControl === "Presenters"
        || (options.productionControl === "Specific" && (options.producerIds ?? []).includes(me))));
      if (!live) return;
      setProducer(!organising && produces);
      // A meeting with a green room (T-600): its organisers and presenters start it.
      setMeetingGreenRoom(m.type !== TOWN_HALL && m.greenRoom === true);
      setManagedMeeting(m.type !== TOWN_HALL && m.managesAttendeeView === true);
      setGreenRoom(!m.eventStartedAt && (m.type === TOWN_HALL ? produces : m.greenRoom === true && (organising || role === CallRole.Presenter)));
    }).catch(() => undefined);
    return () => { live = false; };
  }, [meetingId, organising, presenting, me, role]);
  const startTownHall = () => {
    if (!meetingId) return;
    setStartFailed(false);
    void townHallsApi.start(meetingId).then(() => setGreenRoom(false)).catch(() => setStartFailed(true));
  };
  const canMic = (permissions & CallPermission.Microphone) !== 0;
  // My microphone's level under the mic button (T-333); a stand-in connection without a meter shows an empty bar.
  const micLevel = useCallback((listener: (level: number) => void) => connection.onMicLevel?.(listener) ?? (() => undefined), [connection]);
  const canCamera = (permissions & CallPermission.Camera) !== 0;
  const canShare = (permissions & CallPermission.ScreenShare) !== 0;
  // Recorded under explicit consent (T-768): the mic, camera and share buttons ask first.
  const consent = useRecordingConsent(call, me, permissions);
  // Rewinding a live town hall (T-1020): where its audience is watching, or null while they watch live. "Reactions and hand raising are only
  // available when the event is live."
  const rewindable = useRewind(callId, guestCode, viewOnly && !fullMeeting && role === CallRole.Attendee && (townHall || guestCode !== null || chatHost !== null));
  const [rewoundAt, setRewoundAt] = useState<number | null>(null);
  const [replaying, setReplaying] = useState(true);
  const rewound = rewindable !== null && rewoundAt !== null;
  const goLive = () => { setRewoundAt(null); setReplaying(true); };
  // The event was restarted or is over: what was kept is gone.
  useEffect(() => { if (rewindable === null) goLive(); }, [rewindable]);
  const canReact = (permissions & CallPermission.React) !== 0 && !rewound;
  // "Allow raise hands" off (T-704): an attendee has no hand to raise; one already up can still come down.
  const canRaise = (permissions & CallPermission.NoHand) === 0 && !rewound;
  // Real-time text (T-639): on for everyone once someone allowed turns it on; the panel opens when it does.
  const canRtt = (permissions & CallPermission.RealTimeText) !== 0;
  // A town hall's attendee chat (T-647): open while the organiser has it on (my right to write) or while there are comments to read.
  const canComment = (permissions & CallPermission.Comment) !== 0;
  const [commentsOpen, setCommentsOpen] = useState(false);
  // A town hall's polls reach its attendees (T-811), who read none of its chat.
  const [pollsOpen, setPollsOpen] = useState(false);
  const townHallPolls = useTownHallPolls(meetingId, townHall && role === CallRole.Attendee);
  useNewPollOpens(townHallPolls, () => setPollsOpen(true));
  // Annotations (T-640): my meeting policy may take them away — no marking my screen for others, no marks on theirs.
  const canAnnotate = (permissions & CallPermission.Annotate) !== 0;
  const canMark = canReact && canAnnotate;
  const [rttOpen, setRttOpen] = useState(false);
  const rttOn = snapshot.rtt === true;
  useEffect(() => { if (rttOn) setRttOpen(true); }, [rttOn]);
  // Voices only (T-592): the meeting prevents screen captures and this app cannot keep them out.
  const audioOnly = (permissions & CallPermission.AudioOnly) !== 0;
  // My organisation's policy turns video off both ways (T-671): shared screens still come.
  const noVideo = (permissions & CallPermission.NoVideo) !== 0;
  // ... and audio (T-672): I neither speak nor hear.
  const noAudio = (permissions & CallPermission.NoAudio) !== 0;
  // Marks on a shared screen (T-366): anyone who may react draws once the person sharing allows it; they or an organiser wipe them.
  const canClearMarks = snapshot.annotation === connection.selfId || (permissions & CallPermission.Moderate) !== 0;
  const aspectOf = (track: MediaStreamTrack) => { const size = track.getSettings?.() ?? {}; return size.width && size.height ? size.width / size.height : 16 / 9; };
  // "Manage what attendees see" (T-334): organisers and those given production control pick who a town hall's audience sees.
  const manages = ((townHall && attendeeView !== "Off") || managedMeeting) && (permissions & (CallPermission.Moderate | CallPermission.Produce)) !== 0;
  const previewing = attendeeView === "Preview";
  // With preview my changes wait in a queue only I see, starting from what is live; "Send live" sends them together.
  const current = previewing && draft !== null ? draft : snapshot.onScreen;
  // On stage: presenters and those running it, and attendees brought on screen (T-602).
  const stageIds = (call?.participants ?? []).filter((x) => x.broughtOnScreen || (x.role !== CallRole.Attendee && x.role !== null && x.role !== undefined))
    .map((x) => x.userId);
  const toggleOnScreen = (id: string) => {
    // Until a choice everyone on stage and every shared screen shows; a screen is "screen:<id>".
    const shown = current ?? [...snapshot.participants.map((x) => x.id).filter((x) => stageIds.includes(x)), ...snapshot.sharing.map((x) => `screen:${x}`)];
    const next = shown.includes(id) ? shown.filter((x) => x !== id) : [...shown, id].slice(-7);
    if (previewing) setDraft(next); else connection.setOnScreen(next);
  };
  // The desktop app's global mute shortcut (docs/00 D69), whatever window is in front.
  // Windows locked (T-681; Microsoft Support "Use video in Microsoft Teams", read 2026-12-15: Settings > Privacy, "Turn off my camera
  // and mic when my screen locks"): when chosen in the app's settings, both go off; turning them on again is mine to do.
  useEffect(() => onHost((message) => {
    if (message.type !== "screenLocked" || !offWhenLocked()) return;
    if (snapshot.micOn) connection.setMic(false);
    if (snapshot.cameraOn) void connection.setCamera(false).catch(() => undefined);
  }), [connection, snapshot.micOn, snapshot.cameraOn]);
  useEffect(() => onHost((message) => { if (message.type === "toggleMute" && canMic) connection.setMic(!snapshot.micOn); }),
    [canMic, connection, snapshot.micOn]);
  // Keyboard (spec 9.3): Ctrl+Shift+M microphone, Ctrl+Shift+O camera, Ctrl+Shift+K hand (T-153, T-154); Ctrl+Shift+H leaves (T-382) and
  // Ctrl+Shift+L tells a screen reader who has a hand up (T-383) (Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14).
  const [handsSaid, setHandsSaid] = useState("");
  // My speaker off: I hear nobody, the others still hear me (T-391; "Toggle speaker." Ctrl+Shift+U on the same page).
  const [speakerOff, setSpeakerOff] = useState(joinedWithoutAudio);
  // Without audio (T-700), turning my mic on brings the call's sound back as well, once.
  const [withoutAudio, setWithoutAudio] = useState(joinedWithoutAudio);
  useEffect(() => {
    if (!withoutAudio || !snapshot.micOn) return;
    setWithoutAudio(false);
    setSpeakerOff(false);
  }, [withoutAudio, snapshot.micOn]);
  // Spatial audio (T-587): with more than two in the call, in the gallery, not in music mode.
  const [spatialOn, setSpatialOn] = useState(() => readDevicePrefs().spatialAudio);
  const gallery = useRef<HTMLDivElement>(null);
  const spatial = !speakerOff && !rewound && spatialApplies(spatialOn, snapshot.participants.length + 1, !arrangement.big && shownLayout === "grid"
    && sharing.length === 0, snapshot.musicMode === true);
  useSpatialAudio(spatial && !snapshot.onHold, snapshot.audio, snapshot.audioOwners, speaker, gallery);
  const handNames = snapshot.hands.map((id) => id === connection.selfId ? t("call.you") : snapshot.participants.find((p) => p.id === id)?.name ?? "")
    .filter(Boolean).join(", ");
  // What is on right now: a second press may come before the listener below is set again, and would repeat the first (BUG-351).
  const now = useRef(snapshot);
  now.current = snapshot;
  // On Windows' taskbar (T-1026; Microsoft Support "Mute and unmute your mic in Microsoft Teams", read 2026-12-28: "you can mute or unmute your
  // mic from your Windows taskbar", by its icon or Windows+Alt+K). What was chosen there may not come true (muted by an organiser, no
  // microphone): the taskbar is told what is.
  useEffect(() => { if (canMic) micHost(snapshot.micOn); }, [canMic, snapshot.micOn]);
  const micSaid = useRef(0);
  useEffect(() => canMic ? () => { window.clearTimeout(micSaid.current); micHost(null); } : undefined, [canMic]);
  useEffect(() => onHost((message) => {
    if (message.type !== "mic" || !canMic) return;
    if (message.on !== now.current.micOn) connection.setMic(message.on);
    window.clearTimeout(micSaid.current);
    micSaid.current = window.setTimeout(() => micHost(now.current.micOn), 500);
  }), [canMic, connection]);
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (!event.ctrlKey || !event.shiftKey || event.altKey || event.metaKey) return;
      if (event.code === "KeyM" && canMic) connection.setMic(!now.current.micOn);
      else if (event.code === "KeyO" && canCamera) void connection.setCamera(!now.current.cameraOn).catch(() => undefined);
      else if (event.code === "KeyK" && (canRaise || handUp)) connection.setHand(!handUp);
      else if (event.code === "KeyH") onHangUp();
      else if (event.code === "KeyU") setSpeakerOff((off) => !off);
      // "Go to sharing toolbar." Ctrl+Shift+Spacebar (T-392): the bar shown while I share.
      else if (event.code === "Space" && snapshot.sharingScreen) callRoot.current?.querySelector<HTMLElement>(".bc-call-presenting-bar button:not(:disabled)")?.focus();
      // Ctrl+Shift+E ("Toggle share content tray", T-388): BlueChat's tray is the browser's picker, opened as the share button does.
      else if (event.code === "KeyE" && canShare && !snapshot.sharingScreen && "getDisplayMedia" in (navigator.mediaDevices ?? {}))
        void connection.shareScreen().catch(() => undefined);
      // A new text each time, so the same list is read again when asked again.
      else if (event.code === "KeyL") setHandsSaid((said) => (handNames ? t("call.handsAre", { names: handNames }) : t("call.noHands")) + (said.endsWith(" ") ? "" : " "));
      else return;
      event.preventDefault();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [connection, canMic, canCamera, canShare, handUp, snapshot.sharingScreen, onHangUp, handNames, t]); // callRoot is a ref
  // The shared screen's zoom and pan from the keyboard (T-384, T-385).
  const watchingScreen = arrangement.screen !== null;
  useEffect(() => {
    if (!watchingScreen) return;
    window.addEventListener("keydown", onZoomKey);
    return () => window.removeEventListener("keydown", onZoomKey);
  }, [watchingScreen, onZoomKey]);
  // Full screen (T-387; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14: "Toggle full screen." F11): the call
  // fills the screen, from F11 or the View menu; Esc (the browser's) or F11 again leaves.
  const callRoot = useRef<HTMLElement>(null);
  const [fullScreen, setFullScreen] = useState(false);
  const toggleFullScreen = useCallback(() => {
    if (document.fullscreenElement) void document.exitFullscreen?.().catch(() => undefined);
    else void callRoot.current?.requestFullscreen?.().catch(() => undefined);
  }, []);
  useEffect(() => {
    const onChange = () => setFullScreen(document.fullscreenElement !== null && document.fullscreenElement === callRoot.current);
    const onKey = (event: KeyboardEvent) => {
      if (event.code !== "F11" || event.ctrlKey || event.altKey || event.shiftKey || event.metaKey) return;
      event.preventDefault();
      toggleFullScreen();
    };
    document.addEventListener("fullscreenchange", onChange);
    window.addEventListener("keydown", onKey);
    return () => { document.removeEventListener("fullscreenchange", onChange); window.removeEventListener("keydown", onKey); };
  }, [toggleFullScreen]);
  // Hold Ctrl+Space to unmute for a moment (T-381; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14:
  // "Temporarily unmute. Ctrl+Spacebar"): only while muted by myself, not while typing; letting go mutes again. Only once turned on in
  // Settings > Privacy (T-432), as Teams asks for "Keyboard shortcut to unmute".
  const talking = useRef(false);
  const keyboardUnmute = useSession((state) => state.settings?.keyboardUnmute === true);
  useEffect(() => {
    if (!keyboardUnmute) return;
    const typing = (target: EventTarget | null) => target instanceof HTMLElement
      && (target.isContentEditable || ["INPUT", "TEXTAREA", "SELECT"].includes(target.tagName));
    const onDown = (event: KeyboardEvent) => {
      if (event.code !== "Space" || !event.ctrlKey || event.shiftKey || event.altKey || event.metaKey || typing(event.target)) return;
      event.preventDefault();
      if (talking.current || event.repeat || snapshot.micOn || !canMic || snapshot.mutedByOthers) return;
      talking.current = true;
      connection.setMic(true);
    };
    const onUp = (event: KeyboardEvent) => {
      if (!talking.current || (event.code !== "Space" && event.key !== "Control")) return;
      talking.current = false;
      connection.setMic(false);
    };
    const onBlur = () => { if (talking.current) { talking.current = false; connection.setMic(false); } };
    window.addEventListener("keydown", onDown);
    window.addEventListener("keyup", onUp);
    window.addEventListener("blur", onBlur);
    return () => { window.removeEventListener("keydown", onDown); window.removeEventListener("keyup", onUp); window.removeEventListener("blur", onBlur); };
  }, [connection, canMic, snapshot.micOn, snapshot.mutedByOthers, keyboardUnmute]);
  // Organisers and presenters let people in (Teams' default); a presenter must be in the room, which they are here.
  // The meeting's options for those who run it and its presenters: presenters let people in too unless they keep it to the organisers
  // (T-368); who may start the recording (T-371). The API decides in the end.
  const [roomOptions, setRoomOptions] = useState<Pick<MeetingOptions, "lobbyAdmitters" | "recorders"> | null>(null);
  // The meeting's options, changed during the meeting by those who run it (T-374): read again when the dialog closes.
  const [optionsOf, setOptionsOf] = useState<Meeting | null>(null);
  const [optionsRead, setOptionsRead] = useState(0);
  useEffect(() => {
    setRoomOptions(null);
    if (!meetingId || !(runsMeeting(role) || role === CallRole.Presenter)) return;
    let live = true;
    void meetingsApi.options(meetingId).then((o) => { if (live) setRoomOptions(o); }).catch(() => undefined);
    return () => { live = false; };
  }, [meetingId, role, optionsRead]);
  // Language interpretation (T-597, T-599): the meeting's interpreters come with the call, so a change reaches everyone at once.
  const interpreters: MeetingInterpreter[] = call?.interpreters ?? [];
  // What I listen in (T-597) and how loud the original is beside it, kept on this device.
  const [listen, setListen] = useState(() => localStorage.getItem("bc.call.listen") ?? "");
  const [balance, setBalance] = useState(() => { const kept = Number(localStorage.getItem("bc.call.balance") ?? "0.25"); return kept >= 0 && kept <= 1 ? kept : 0.25; });
  const interpreting = interpretingNow(interpreters, call?.participants);
  // Names edited for the meeting (T-664), by node id: "(edited)" on their tiles.
  const renamed = new Set((call?.participants ?? []).filter((p) => p.nameEdited).map((p) => p.userId.replace(/-/g, "")));
  const listenable = choosableLanguages(interpreters, interpreting);
  const myInterpreting = interpreting.filter((i) => me !== undefined && i.userId.replace(/-/g, "").toLowerCase() === me.replace(/-/g, "").toLowerCase());
  const openOptions = () => {
    if (!meetingId) return;
    void meetingsApi.get(meetingId).then(setOptionsOf).catch(() => undefined);
  };
  const admits = runsMeeting(role) || (role === CallRole.Presenter && roomOptions?.lobbyAdmitters !== "Organizers");
  // Ctrl+Shift+Y lets in whoever waits, as the lobby notice's button does (T-386; Microsoft Support "Keyboard shortcuts for Microsoft
  // Teams", read 2026-12-14: "Admit people from lobby notification.").
  const waitingIds = admits && call ? call.participants.filter((p) => p.response === CallResponse.Lobby).map((p) => p.userId) : [];
  const callIdForLobby = call?.id;
  useEffect(() => {
    if (waitingIds.length === 0 || !callIdForLobby) return;
    const onKey = (event: KeyboardEvent) => {
      if (!event.ctrlKey || !event.shiftKey || event.altKey || event.metaKey || event.code !== "KeyY") return;
      event.preventDefault();
      void callsApi.lobby(callIdForLobby, [], true).catch(() => undefined);
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [waitingIds.length, callIdForLobby]);
  const recorders = roomOptions?.recorders ?? "OrganizersAndPresenters";
  const mayRecord = role === null || (recorders !== "NoOne" && (runsMeeting(role) || (role === CallRole.Presenter && recorders === "OrganizersAndPresenters")));
  const mayStopRecording = role === null || runsMeeting(role) || (role === CallRole.Presenter && recorders === "OrganizersAndPresenters");
  const [lobbyMuted, setLobbyMuted] = useState(false);
  useLobbyChime(call, admits && !lobbyMuted);
  useDelegateJoinTone(call);
  const [adding, setAdding] = useState(false);
  const [transferring, setTransferring] = useState(false);
  const [consulting, setConsulting] = useState(false);
  const calls = useCalls();
  const [showCode, setShowCode] = useState(false);
  const [captionsOn, setCaptionsOn] = useState(false);
  // "a Context button appears in the call controls" (T-784): what the one who transferred the call to me said about it.
  const callContext = useCallContext(call, me);
  const [showContext, setShowContext] = useState(false);
  const [chatting, setChatting] = useState(false);
  // "When someone sends a new message, a red dot will appear on" the chat button (T-930), until the chat is opened.
  const [chatNews, setChatNews] = useState(false);
  const [guestChatOff, setGuestChatOff] = useState(false);
  const guestChats = (guestCode !== null || chatHost !== null) && !guestChatOff && !fullMeeting;
  useEffect(() => {
    setChatNews(false);
    if (chatting || !conversationId) return;
    return onEvent((event) => {
      const payload = event.payload as { conversationId?: unknown; message?: { senderId?: unknown } } | null;
      if (event.type === "chat.message.created" && payload?.conversationId === conversationId && payload.message?.senderId && payload.message.senderId !== me) setChatNews(true);
    });
  }, [chatting, conversationId, me]);
  // New chat messages float over the call while the chat is closed, unless turned off on this device (T-367).
  const [bubbles, setBubbles] = useState(() => localStorage.getItem("bc.call.bubbles") !== "off");
  const [asking, setAsking] = useState(false);
  const [breaking, setBreaking] = useState(false);
  const [noting, setNoting] = useState(false);
  const [appsOpen, setAppsOpen] = useState(false);
  const [healthOpen, setHealthOpen] = useState(false);
  // The stage timer's controls (T-746), for those who run the meeting or present.
  const [timing, setTiming] = useState(false);
  const mayTime = runsMeeting(role) || role === CallRole.Presenter;
  // The smaller meeting window (T-695, `mini` above; Microsoft Support "Multitask during a Microsoft Teams meeting", read 2026-12-15: "a smaller meeting
  // window will appear in the corner of your screen" … "You can also control your mic and camera, share content, and leave the meeting."):
  // the call shrinks to a corner, the app behind it works as usual, and the call goes on (its sound keeps playing).
  // In it, "Show only active speaker" or "Show more people" (T-696; same page): one picture, or up to four people, speaker first.
  const [miniMore, setMiniMore] = useState(() => localStorage.getItem("bc.call.miniMore") === "on");
  const toggleMiniMore = () => setMiniMore((on) => { localStorage.setItem("bc.call.miniMore", on ? "off" : "on"); return !on; });
  const minimize = () => {
    if (document.fullscreenElement) void document.exitFullscreen?.().catch(() => undefined);
    setMini(true);
  };
  // Breakout rooms are run from the meeting they belong to, also while its organiser is in one of them.
  const breakoutMeeting = breakoutOf ?? meetingId;
  // People of the meeting choose their own room when the organiser lets them (T-168).
  const breakoutState = useBreakoutState(breakoutMeeting ?? null, !runsMeeting(role));
  const choosable = breakoutState?.selfSelect && !breakoutState.manages && breakoutState.rooms.some((r) => r.open) ? breakoutState : null;
  // Organisers and the presenters they made breakout room managers run the rooms (T-714).
  const managesRooms = runsMeeting(role) || breakoutState?.manages === true;
  const [choosing, setChoosing] = useState(false);
  const local = connection.localStream;
  // What lies over a shared screen, here and in its own window: the marks, and the meeting's watermark.
  const markedOn = (sharer: string, of: MediaStreamTrack) => snapshot.annotation === sharer && <ScreenMarks marks={snapshot.marks} aspect={aspectOf(of)} lasers={snapshot.lasers}
    onPoint={canMark ? (at, color) => connection.point(at, color) : undefined}
    onMark={canMark ? (markId, color, points) => connection.mark(markId, color, points) : undefined}
    onClear={canClearMarks ? () => connection.clearMarks() : undefined} />;
  const liveButton = (sharer: string, of: string) => {
    const live = current === null || current.includes(`screen:${sharer}`);
    return manages && <button type="button" className="bc-call-screen-live" aria-pressed={live}
      aria-label={t(live ? "townHall.takeScreenOff" : "townHall.bringScreenOn", { name: of })}
      onClick={() => toggleOnScreen(`screen:${sharer}`)}>{live ? <EyeOutlined aria-hidden="true" /> : <EyeInvisibleOutlined aria-hidden="true" />}</button>;
  };
  const sharedWatermark = watermark?.sharedContent && <Watermark text={watermark.text} opacity={watermark.sharedContentOpacity} pattern={watermark.sharedContentPattern} />;
  const videoWatermark = watermark?.video && <Watermark text={watermark.text} opacity={watermark.videoOpacity} pattern={watermark.videoPattern} />;
  const nameOf = (id: string | undefined) => snapshot.participants.find((p) => p.id === id)?.name ?? "";
  const mayOpenWindow = useMemo(canOpenSharedWindow, []);
  const windowButton = (sharer: string) => mayOpenWindow && <button type="button" className="bc-call-screen-window" data-sharer={sharer}
    aria-label={t("call.shareWindowOf", { name: nameOf(sharer) })} title={t("call.shareWindow")}
    onClick={() => shareWindows.show(sharer, t("call.screenOf", { name: nameOf(sharer) }))}><ExportOutlined aria-hidden="true" /></button>;
  // Back from its window, the keyboard is on the button that opens it, unless it is already somewhere else.
  const wasElsewhere = useRef<string[]>([]);
  const elsewhereKey = elsewhere.join(",");
  useEffect(() => {
    const now = elsewhereKey ? elsewhereKey.split(",") : [];
    const returned = wasElsewhere.current.find((id) => !now.includes(id));
    wasElsewhere.current = now;
    if (returned && document.activeElement === document.body)
      callRoot.current?.querySelector<HTMLElement>(`.bc-call-screen-window[data-sharer="${returned}"]`)?.focus();
  }, [elsewhereKey]);
  // Several people in the smaller window, unless content is shared: then the content.
  const miniPeople = miniMore && !sharedOnScreen;
  const top = useTopWindow(t("call.title"));
  const smallCall = (back: () => void, onTop = false) => <>
      {miniPeople && <div className="bc-call-mini-stage bc-call-mini-people">
        {[...snapshot.participants].sort((a, b) => Number(b.id === snapshot.speaker) - Number(a.id === snapshot.speaker)).slice(0, 4).map((p) => {
          const track = incomingOff ? undefined : snapshot.video.get(p.id);
          return <figure key={p.id} className={`bc-call-tile${snapshot.speaker === p.id ? " bc-call-speaking" : ""}`} onDoubleClick={back}>
            {track ? <TrackVideo track={track} label={p.name} muted /> : <CallFace person={p} name={p.name} />}
            {track && videoWatermark}
            <figcaption>{p.name}</figcaption></figure>;
        })}
        {snapshot.participants.length === 0 && <figure className="bc-call-tile"><figcaption>{t("call.waiting")}</figcaption></figure>}
      </div>}
      {!miniPeople && (() => {
        // The shared content if any, otherwise whoever speaks (or the first person), small.
        const screenId = arrangement.screen && snapshot.video.get(`screen:${arrangement.screen}`) ? arrangement.screen : null;
        const person = snapshot.participants.find((p) => p.id === snapshot.speaker) ?? snapshot.participants[0];
        const track = screenId ? snapshot.video.get(`screen:${screenId}`) : person && !incomingOff ? snapshot.video.get(person.id) : undefined;
        const label = screenId ? snapshot.participants.find((p) => p.id === screenId)?.name ?? "" : person?.name ?? t("call.waiting");
        return <figure className="bc-call-tile bc-call-mini-stage" onDoubleClick={back}>
          {track ? <TrackVideo track={track} label={label} muted /> : <CallFace person={screenId ? snapshot.participants.find((p) => p.id === screenId) : person} name={label} />}
          {track && (screenId ? sharedWatermark : videoWatermark)}
          <figcaption>{label}</figcaption>
        </figure>;
      })()}
      <div className="bc-call-mini-bar" role="toolbar" aria-label={t("call.miniWindow")}>
        <button type="button" aria-pressed={!snapshot.micOn} disabled={!canMic}
          aria-label={!canMic ? t("call.micLocked") : snapshot.micOn ? t("call.mute") : t("call.unmute")} onClick={() => connection.setMic(!snapshot.micOn)}>
          {snapshot.micOn ? <AudioOutlined aria-hidden="true" /> : <AudioMutedOutlined aria-hidden="true" />}</button>
        <button type="button" aria-pressed={!snapshot.cameraOn} disabled={!canCamera}
          aria-label={!canCamera ? t("call.cameraLocked") : snapshot.cameraOn ? t("call.cameraOff") : t("call.cameraOn")}
          onClick={() => void connection.setCamera(!snapshot.cameraOn).catch(() => undefined)}><VideoCameraOutlined aria-hidden="true" /></button>
        {canShare && "getDisplayMedia" in (navigator.mediaDevices ?? {}) && <button type="button" aria-pressed={snapshot.sharingScreen}
          aria-label={snapshot.sharingScreen ? t("call.stopSharing") : t("call.shareScreen")}
          onClick={() => void (snapshot.sharingScreen ? connection.stopSharing() : connection.shareScreen()).catch(() => undefined)}>
          <DesktopOutlined aria-hidden="true" /></button>}
        <button type="button" aria-pressed={miniMore} aria-label={t("call.miniMore")} title={t("call.miniMore")} onClick={toggleMiniMore}>
          <TeamOutlined aria-hidden="true" /></button>
        {!onTop && canStayOnTop() && <button type="button" aria-label={t("call.stayOnTop")} title={t("call.stayOnTop")} onClick={() => void top.open()}>
          <PushpinOutlined aria-hidden="true" /></button>}
        <button type="button" aria-label={t("call.restore")} onClick={back}><ArrowsAltOutlined aria-hidden="true" /></button>
        <button type="button" className="bc-call-hangup" aria-label={t("call.hangUp")} onClick={onHangUp}><PhoneOutlined aria-hidden="true" /></button>
      </div>
  </>;
  return (
    <section ref={callRoot} className={`bc-call${snapshot.sharingScreen ? " bc-call-presenting" : ""}`}
      data-gallery-top={galleryTop && !swapped && arrangement.screen && snapshot.video.get(`screen:${arrangement.screen}`) ? true : undefined}
      data-gallery-side={gallerySide ? true : undefined}
      data-swapped={swapped && arrangement.screen && snapshot.video.get(`screen:${arrangement.screen}`) ? true : undefined} aria-label={t("call.title")}
      style={(callPalette || meetingTheme ? { ...callPalette, ...themeStyle(meetingTheme) } : undefined) as React.CSSProperties | undefined}
      data-theme={callPalette ? "dark" : undefined} data-mini={mini ? true : undefined}>
      {mini && smallCall(() => setMini(false))}
      {/* The same, over every window, while the call's tab is out of sight (T-1032). */}
      {top.child && createPortal(<section className="bc-call" aria-label={t("call.title")} data-mini data-theme={callPalette ? "dark" : undefined}
        style={(callPalette || meetingTheme ? { ...callPalette, ...themeStyle(meetingTheme) } : undefined) as React.CSSProperties | undefined}>
        {smallCall(() => { showWindowHost(); window.focus(); top.close(); }, true)}
      </section>, top.child.root)}
      {meetingTheme?.logo && <img className="bc-call-theme-logo" src={meetingTheme.logo} alt="" data-testid="call-theme-logo" />}
      {meetingLabel && <span className="bc-call-label" role="note" title={meetingLabel.description ?? undefined}>
        <LockOutlined aria-hidden="true" /> {t("call.sensitivity", { name: meetingLabel.name })}</span>}
      {snapshot.sharingScreen && <div className="bc-call-presenting-bar" role="status">
        <span>{snapshot.sharePaused ? t("call.sharePausedNote") : snapshot.sharingSound ? t("call.youShareWithSound") : t("call.youShare")}</span>
        {/* Pause and resume (T-851): attendees keep the last frame meanwhile. */}
        {!snapshot.sharingVideo && <button type="button" aria-pressed={snapshot.sharePaused === true}
          onClick={() => void connection.pauseSharing(snapshot.sharePaused !== true)}>{t(snapshot.sharePaused ? "call.shareResume" : "call.sharePause")}</button>}
        {snapshot.canShareSound && <button type="button" aria-pressed={snapshot.sharingSound}
          onClick={() => connection.setShareSound(!snapshot.sharingSound)}>{t("call.includeSound")}</button>}
        {(canAnnotate || snapshot.annotation === connection.selfId) && <button type="button" aria-pressed={snapshot.annotation === connection.selfId}
          onClick={() => connection.annotate(snapshot.annotation !== connection.selfId)}>
          {t(snapshot.annotation === connection.selfId ? "call.marksStop" : "call.marksStart")}</button>}
        {/* My video beside my content for everyone (T-503), with my camera on. */}
        <button type="button" aria-pressed={snapshot.besideContent === true} disabled={!snapshot.cameraOn}
          onClick={() => connection.setBesideContent(snapshot.besideContent !== true)}>{t("call.besideContent")}</button>
        {/* Edit my view (T-717): position and size, seen by everyone as I change them. */}
        {snapshot.besideContent === true && snapshot.cameraOn && <>
          <label>{t("call.besidePosition")}{" "}<select value={snapshot.besideSide ?? "left"}
            onChange={(e) => connection.setBesideLayout(e.target.value as BesideSide, snapshot.besideSize ?? BESIDE_DEFAULT)}>
            <option value="left">{t("call.besideLeft")}</option><option value="right">{t("call.besideRight")}</option></select></label>
          <label>{t("call.besideSize")}{" "}<input type="range" min={BESIDE_MIN} max={BESIDE_MAX} step={2} value={snapshot.besideSize ?? BESIDE_DEFAULT}
            onChange={(e) => connection.setBesideLayout(snapshot.besideSide ?? "left", Number(e.target.value))} /></label>
        </>}
        <button type="button" onClick={() => void connection.stopSharing().catch(() => undefined)}>{t("call.stopSharing")}</button>
      </div>}
      {snapshot.sharingScreen && snapshot.annotation === connection.selfId && connection.localScreen && <figure className="bc-call-tile bc-call-screen bc-call-own-screen">
        <div className="bc-call-screen-scroll"><div className="bc-call-screen-picture"><TrackVideo track={connection.localScreen} label={t("call.yourScreen")} muted />
          <ScreenMarks marks={snapshot.marks} aspect={aspectOf(connection.localScreen)} onMark={canMark ? (markId, color, points) => connection.mark(markId, color, points) : undefined}
            lasers={snapshot.lasers} onPoint={canMark ? (at, color) => connection.point(at, color) : undefined}
            onClear={() => connection.clearMarks()} /></div></div>
        <figcaption>{t("call.yourScreen")}</figcaption>
      </figure>}
      {meetingId && call && <StageTimer callId={callId} timer={call.timer} canSet={mayTime} open={timing} />}
      <p className="bc-call-status" role="status">
        {snapshot.state === "connecting" ? t("call.connecting") : snapshot.state === "reconnecting" ? t("call.reconnecting")
          : snapshot.onHold ? t("call.youHold")
          : !meetingId && snapshot.participants.length > 0 && snapshot.participants.every((p) => snapshot.held.includes(p.id)) ? t("call.theyHold")
          : typeof call?.audience === "number" ? t("townHall.watching", { count: call.audience })
          : snapshot.participants.length === 0 ? t("call.waiting") : t("call.inCall", { count: snapshot.participants.length + 1 })}
      </p>
      {shareWindows.open.map((shared) => {
        const track = snapshot.video.get(`screen:${shared.sharer}`);
        return <SharedContentWindow key={shared.sharer} shared={shared} track={track} name={nameOf(shared.sharer)} onBack={() => shareWindows.back(shared.sharer)}
          over={track && <>{sharedWatermark}{markedOn(shared.sharer, track)}</>} />;
      })}
      {elsewhere.length > 0 && <div className="bc-call-elsewhere">
        {elsewhere.map((id) => <p key={id}><span role="status">{t("call.shareWindowOpen", { name: nameOf(id) })}</span>
          <button type="button" onClick={() => shareWindows.back(id)}>{t("call.shareWindowBack")}</button>
          {liveButton(id, nameOf(id))}</p>)}
      </div>}
      {shareWindows.blocked && <div className="bc-call-notice" role="alert">
        <span>{t("call.shareWindowBlocked")}</span>
        <button type="button" onClick={shareWindows.forgetBlocked}>{t("call.dismiss")}</button>
      </div>}
      {arrangement.screen && (() => {
        const id = arrangement.screen;
        const track = snapshot.video.get(`screen:${id}`);
        const name = snapshot.participants.find((p) => p.id === id)?.name ?? "";
        const size = shareSize ?? (eventLayout === "speakers" ? SPEAKERS_SHARE : null);
        const shown = size ?? (shownLayout === "content" ? 70 : 60);
        // The presenter's chosen side and width beside the content (T-717).
        const placed = arrangement.beside === id ? snapshot.states[id] : undefined;
        const besideColumns = placed ? (placed.side === "right" ? `1fr minmax(8rem, ${placed.size ?? BESIDE_DEFAULT}%)` : `minmax(8rem, ${placed.size ?? BESIDE_DEFAULT}%) 1fr`) : undefined;
        const otherId = arrangement.screens[1];
        const other = otherId === undefined ? undefined : snapshot.video.get(`screen:${otherId}`);
        const otherName = snapshot.participants.find((p) => p.id === otherId)?.name ?? "";
        const soloButton = (sharer: string) => <button type="button" className="bc-call-screen-solo" onClick={() => setSoloScreen(sharer)}>{t("call.onlyThisScreen")}</button>;
        return track && <><figure key={`screen-${id}`} className={`bc-call-tile bc-call-screen${other ? " bc-call-screen-two" : ""}${shownLayout === "content" ? " bc-call-screen-large" : ""}${arrangement.beside === id ? " bc-call-screen-beside" : ""}`}
          data-stage={eventLayout ?? undefined} data-side={placed?.side ?? undefined}
          style={{ ["--bc-share-height" as string]: `${shown}vh`, ...(size === null ? {} : { blockSize: `${size}vh`, maxBlockSize: `${size}vh` }), ...(besideColumns ? { gridTemplateColumns: besideColumns } : {}) }}>
          {arrangement.beside === id && (() => {
            const face = incomingOff ? undefined : snapshot.video.get(id);
            return <div className="bc-call-beside">{face ? <TrackVideo track={face} label={name} muted />
              : <CallFace person={snapshot.participants.find((p) => p.id === id)} name={name} />}</div>;
          })()}
          <div className="bc-call-screen-scroll" data-zoomed={zoom > 1 && !other} ref={attachScreenScroll}>
            <div className="bc-call-screen-picture" style={{ inlineSize: `${other ? 100 : zoom * 100}%`, blockSize: `${other ? 100 : zoom * 100}%` }}><TrackVideo track={track} label={t("call.screenOf", { name })} muted />
              {sharedWatermark}
              {markedOn(id, track)}</div>
          </div>
          <figcaption>{t("call.screenOf", { name })}</figcaption>
          {liveButton(id, name)}
          {other && otherId !== undefined && <>
            <div className="bc-call-screen-tools">{soloButton(id)}{windowButton(id)}</div>
            <div className="bc-call-screen-other">
              <TrackVideo track={other} label={t("call.screenOf", { name: otherName })} muted />
              {sharedWatermark}
              {markedOn(otherId, other)}
              <span className="bc-call-screen-name">{t("call.screenOf", { name: otherName })}</span>
              {liveButton(otherId, otherName)}
              <div className="bc-call-screen-tools">{soloButton(otherId)}{windowButton(otherId)}</div>
            </div>
          </>}
          {swapped ? <button type="button" className="bc-call-swap-back" aria-label={t("call.swapBack")} onClick={() => setSwapped(false)} />
          : !other && <div className="bc-call-zoom" role="group" aria-label={t("call.zoom")}>
            {sharedHere.length > 1 && <button type="button" onClick={() => setSoloScreen(null)}>{t("call.bothScreens")}</button>}
            <button type="button" onClick={() => setSwapped(true)}>{t("call.swapToVideos")}</button>
            <button type="button" aria-label={t("call.zoomOut")} disabled={zoom <= 1} onClick={zoomOut}>−</button>
            <span>{Math.round(zoom * 100)}%</span>
            <button type="button" aria-label={t("call.zoomIn")} disabled={zoomedMost} onClick={zoomIn}>+</button>
            {zoom > 1 && <button type="button" onClick={zoomFit}>{t("call.zoomFit")}</button>}
            {windowButton(id)}
          </div>}
        </figure>
        {galleryAt === "bottom" && !swapped && <div className="bc-call-divider" role="separator" tabIndex={0} aria-orientation="horizontal" aria-label={t("call.shareDivider")}
          aria-valuemin={SHARE_MIN} aria-valuemax={SHARE_MAX} aria-valuenow={shown}
          onKeyDown={(event) => {
            const step = event.key === "ArrowUp" ? -5 : event.key === "ArrowDown" ? 5 : 0;
            if (step) { event.preventDefault(); sizeShare(shown + step); }
            else if (event.key === "Home") { event.preventDefault(); sizeShare(SHARE_MIN); }
            else if (event.key === "End") { event.preventDefault(); sizeShare(SHARE_MAX); }
          }}
          onDoubleClick={() => setShareSize(null)}
          onPointerDown={(event) => {
            event.preventDefault();
            const startY = event.clientY;
            const start = shown;
            const move = (moved: PointerEvent) => sizeShare(start + ((moved.clientY - startY) / window.innerHeight) * 100);
            const up = () => { window.removeEventListener("pointermove", move); window.removeEventListener("pointerup", up); };
            window.addEventListener("pointermove", move);
            window.addEventListener("pointerup", up);
          }} />}</>;
      })()}
      {/* The right-hand gallery's edge (T-689; Microsoft Support "What's new in Microsoft Teams", February 2026, read 2026-12-15: "Resize
          and reshape your right and top galleries during a Teams meeting."): towards the content widens it, the same size as the strip's. */}
      {gallerySide && <div className="bc-call-side-edge" role="separator" tabIndex={0} aria-orientation="vertical"
        aria-label={t("call.sideDivider")} aria-valuemin={STRIP_MIN} aria-valuemax={STRIP_MAX} aria-valuenow={stripSize}
        onKeyDown={(event) => {
          const step = event.key === "ArrowLeft" ? 0.5 : event.key === "ArrowRight" ? -0.5 : 0;
          if (step) { event.preventDefault(); sizeStrip(stripSize + step); }
          else if (event.key === "Home") { event.preventDefault(); sizeStrip(STRIP_MIN); }
          else if (event.key === "End") { event.preventDefault(); sizeStrip(STRIP_MAX); }
        }}
        onDoubleClick={() => sizeStrip(STRIP_DEFAULT)}
        onPointerDown={(event) => {
          event.preventDefault();
          const startX = event.clientX;
          const start = stripSize;
          const rem = parseFloat(getComputedStyle(document.documentElement).fontSize) || 16;
          // The column is 16:9 tiles: a rem of width is 9/16 rem of tile height.
          const move = (moved: PointerEvent) => sizeStrip(start + ((startX - moved.clientX) / rem) * (9 / 16));
          const up = () => { window.removeEventListener("pointermove", move); window.removeEventListener("pointerup", up); };
          window.addEventListener("pointermove", move);
          window.addEventListener("pointerup", up);
        }} />}
      <div ref={gallery} className="bc-call-grid" data-count={Math.max(1, arrangement.tiles.length)} data-layout={arrangement.big ? "speaker" : layout}
        data-speakers={speakerLayout ?? undefined} data-many={!arrangement.big && arrangement.tiles.length > 16 ? true : undefined}
        data-top={galleryTop && arrangement.big ? true : undefined} data-bigs={arrangement.bigs.length > 1 ? arrangement.bigs.length : undefined}
        style={{ "--bc-call-strip": `${stripSize}rem`, ...largeTileStyle(arrangement.bigs.length), "--bc-grid-columns": gridColumns(arrangement.tiles.length),
          // Above the speaker: the strip's rows first, the speaker in the rest.
          ...(galleryTop && arrangement.big ? { gridTemplateRows: `repeat(${Math.max(1, Math.ceil((arrangement.tiles.length - arrangement.bigs.length) / 3))}, auto) ${arrangement.bigs.length > 1 ? "repeat(var(--bc-big-rows), minmax(0, 1fr))" : "minmax(0, 1fr)"}` } : {}),
        } as CSSProperties}>
        {arrangement.big && arrangement.tiles.length > arrangement.bigs.length && <div className="bc-call-strip-edge" role="separator" tabIndex={0} aria-orientation="horizontal"
          aria-label={t("call.stripDivider")} aria-valuemin={STRIP_MIN} aria-valuemax={STRIP_MAX} aria-valuenow={stripSize}
          onKeyDown={(event) => {
            // The edge faces the speaker: towards it makes the strip taller.
            const step = (event.key === "ArrowUp" ? 0.5 : event.key === "ArrowDown" ? -0.5 : 0) * (galleryTop ? -1 : 1);
            if (step) { event.preventDefault(); sizeStrip(stripSize + step); }
            else if (event.key === "Home") { event.preventDefault(); sizeStrip(STRIP_MIN); }
            else if (event.key === "End") { event.preventDefault(); sizeStrip(STRIP_MAX); }
          }}
          onDoubleClick={() => sizeStrip(STRIP_DEFAULT)}
          onPointerDown={(event) => {
            event.preventDefault();
            const startY = event.clientY;
            const start = stripSize;
            const rem = parseFloat(getComputedStyle(document.documentElement).fontSize) || 16;
            // Towards the speaker makes the strip taller: up under it, down above it.
            const move = (moved: PointerEvent) => sizeStrip(start + ((startY - moved.clientY) / rem) * (galleryTop ? -1 : 1));
            const up = () => { window.removeEventListener("pointermove", move); window.removeEventListener("pointerup", up); };
            window.addEventListener("pointermove", move);
            window.addEventListener("pointerup", up);
          }} />}
        {arrangement.tiles.map((id) => {
          const mine = pinnedMe && id === connection.selfId;
          const p = mine ? { id, name: t("call.you") } : snapshot.participants.find((x) => x.id === id);
          // Their video is drawn beside their shared screen (T-503).
          if (!p || id === arrangement.beside) return null;
          const track = mine ? local ?? undefined : incomingOff ? undefined : snapshot.video.get(p.id);
          const classes = ["bc-call-tile", mine && mirrored ? "is-mirrored" : "", snapshot.speaker === p.id ? "bc-call-speaking" : "", arrangement.bigs.includes(p.id) ? "bc-call-big" : "",
            signers.includes(p.id) ? "bc-call-signer" : "", track && fitted.has(p.id) ? "is-fitted" : ""].filter(Boolean).join(" ");
          return (
            <figure key={p.id} className={classes} data-participant={p.id}>
              {track ? <TrackVideo track={track} label={p.name} muted /> : <CallFace person={p} name={p.name} />}
              {track && !mine && videoWatermark}
              {/* Microsoft Support "Express yourself in Teams meetings with live reactions" (read 2026-12-14): reactions "also appear on the
                  profile pictures of participants who send reactions" (T-379); the flying one above already says it to screen readers. */}
              <TileReaction reactions={snapshot.reactions} participant={p.id} branded={branded} />
              <figcaption>{snapshot.spotlights.includes(p.id) && <StarOutlined aria-label={t("call.inSpotlight")} />}
                {snapshot.hands.includes(p.id) && <HandBadge order={snapshot.hands.indexOf(p.id) + 1} />}{p.name}
                {renamed.has(p.id) && <small className="bc-call-edited">{t("call.nameEdited")}</small>}
                {signers.includes(p.id) && <span className="bc-call-signer-tag">{t("call.signer")}</span>}
                {snapshot.held.includes(p.id) && <small className="bc-call-away"><PauseCircleOutlined aria-hidden="true" /> {t("call.awayOnHold")}</small>}
                {snapshot.states[p.id]?.mic === false && <AudioMutedOutlined aria-label={t("call.micOffOf", { name: p.name })} />}</figcaption>
              <div className="bc-call-tile-actions">
                <button type="button" aria-pressed={pinned === p.id} aria-label={mine ? t("call.unpinMe") : t(pinned === p.id ? "call.unpin" : "call.pin", { name: p.name })}
                  onClick={() => setPinned((current) => (current === p.id ? null : p.id))}><PushpinOutlined aria-hidden="true" /></button>
                {track && <button type="button" aria-pressed={fitted.has(p.id)} aria-label={t(fitted.has(p.id) ? "call.fillFrame" : "call.fitFrame", { name: p.name })}
                  onClick={() => toggleFitted(p.id)}>{fitted.has(p.id) ? <ExpandOutlined aria-hidden="true" /> : <CompressOutlined aria-hidden="true" />}</button>}
                {/* "Organizers and presenters can spotlight anyone's video feed" (T-720). */}
                {!mine && (runsMeeting(role) || role === CallRole.Presenter) && <SpotlightButton id={p.id} name={p.name} spotlights={snapshot.spotlights} connection={connection} />}
                {manages && stageIds.includes(p.id) && (() => {
                  const shown = current === null || current.includes(p.id);
                  return <button type="button" aria-pressed={shown} aria-label={t(shown ? "townHall.takeOffScreen" : "townHall.bringOnScreen", { name: p.name })}
                    onClick={() => toggleOnScreen(p.id)}>{shown ? <EyeOutlined aria-hidden="true" /> : <EyeInvisibleOutlined aria-hidden="true" />}</button>;
                })()}
              </div>
            </figure>
          );
        })}
      </div>
      {rewound && <RewindPlayer callId={callId} guestCode={guestCode} parts={rewindable} at={rewoundAt} playing={replaying} speaker={speaker} muted={speakerOff}
        nameOf={(id) => nameOf(id) || call?.participants.find((p) => p.userId.replace(/-/g, "") === id)?.displayName || t("qa.someone")}
        onTime={setRewoundAt} onEnd={goLive} />}
      {arrangement.pages > 1 && !rewound && <nav className="bc-call-pager" aria-label={t("call.pages")}>
        <button type="button" disabled={arrangement.page === 0} aria-label={t("call.previousPage")} onClick={() => setPage(arrangement.page - 1)}>
          <LeftOutlined aria-hidden="true" /></button>
        <span>{t("call.pageOf", { page: arrangement.page + 1, pages: arrangement.pages })}</span>
        <button type="button" disabled={arrangement.page >= arrangement.pages - 1} aria-label={t("call.nextPage")} onClick={() => setPage(arrangement.page + 1)}>
          <RightOutlined aria-hidden="true" /></button>
      </nav>}
      {viewing && <div className="bc-call-view-menu" role="group" aria-label={t("call.view")}>
        {(["grid", "speaker", "content"] as const).map((l) => (
          <button key={l} type="button" aria-pressed={shownLayout === l && !(l === "content" && focusContent && eventLayout === null)} disabled={eventLayout !== null}
            onClick={() => { setLayout(l); setFocusContent(false); setPage(0); }}>{t(`call.layout_${l}`)}</button>))}
        <button type="button" aria-pressed={eventLayout === null && layout === "content" && focusContent} disabled={eventLayout !== null}
          onClick={() => { setLayout("content"); setFocusContent(true); setPage(0); }}>{t("call.layout_focus")}</button>
        {eventLayout && <p className="bc-call-view-note">{t("townHall.layoutChosen")}</p>}
        {/* Videos on the town hall's stage (T-821): organisers and presenters who manage what attendees see. */}
        {manages && townHall && (permissions & CallPermission.ScreenShare) !== 0 && <StageVideos live={snapshot.sharingVideo === true}
          onSend={(video) => connection.shareVideo(video)} onStop={() => connection.stopSharing()} onSound={(on) => connection.setShareSound(on)} />}
        {manages && <fieldset className="bc-call-stage-layout"><legend>{t("townHall.stageLayout")}</legend>
          {STAGE_LAYOUTS.map((l) => <label key={l}><input type="radio" name="bc-stage-layout" checked={(snapshot.stageLayout ?? "content") === l}
            onChange={() => connection.setStageLayout(l)} />{t(`townHall.stageLayout_${l}`)}</label>)}
          {/* "Last updated by" (T-506): producers see who changed the audience's layout last. */}
          {snapshot.stageLayoutBy && <small>{t("townHall.stageLayoutBy", { name: snapshot.stageLayoutBy })}</small>}
        </fieldset>}
        {/* "Focus on speakers in a town hall" (T-854): how the audience sees presenters while nothing is shared. */}
        {manages && townHall && <fieldset className="bc-call-stage-layout"><legend>{t("townHall.speakerLayout")}</legend>
          {SPEAKER_LAYOUTS.map((l) => <label key={l}><input type="radio" name="bc-speaker-layout" checked={snapshot.speakerLayout === l}
            onChange={() => connection.setStageLayout(l)} />{t(`townHall.speakerLayout_${l}`)}</label>)}
          {snapshot.speakerLayoutBy && <small>{t("townHall.stageLayoutBy", { name: snapshot.speakerLayoutBy })}</small>}
        </fieldset>}
        {/* The size of the strip of small tiles beside the speaker (T-353), kept on this device. */}
        <label>{t("call.galleryStrip")}<input type="range" min={STRIP_MIN} max={STRIP_MAX} step={0.5} value={stripSize}
          onChange={(e) => sizeStrip(Number(e.target.value))} /></label>
        <label>{t("call.galleryAt")}<select value={galleryAt} onChange={(e) => {
          const place = e.target.value as GalleryPlace;
          setGalleryAt(place);
          localStorage.removeItem("bc.call.galleryTop");
          if (place === "bottom") localStorage.removeItem("bc.call.galleryAt"); else localStorage.setItem("bc.call.galleryAt", place);
        }}>{(["bottom", "top", "side"] as const).map((place) => <option key={place} value={place}>{t(`call.galleryAt_${place}`)}</option>)}</select></label>
        <label><input type="checkbox" checked={hideSelf} onChange={(e) => setHideSelf(e.target.checked)} />{t("call.hideSelf")}</label>
        <label><input type="checkbox" checked={mirrored} onChange={(e) => setMirrored(e.target.checked)} />{t("call.mirror")}</label>
        <label><input type="checkbox" checked={hideCameraOff} onChange={(e) => setHideCameraOff(e.target.checked)} />{t("call.hideCameraOff")}</label>
        <label><input type="checkbox" checked={fullScreen} onChange={toggleFullScreen} />{t("call.fullScreen")}</label>
        <label><input type="checkbox" checked={speakerOff} onChange={(e) => setSpeakerOff(e.target.checked)} />{t("call.speakerOff")}</label>
        {/* High-fidelity music mode during the call (T-500); not while my screen's sound is mixed into my microphone. */}
        <label><input type="checkbox" checked={snapshot.musicMode === true} disabled={snapshot.sharingSound}
          onChange={(e) => void connection.setMusicMode?.(e.target.checked).catch(() => undefined)} />{t("devices.musicMode")}</label>
        {/* Language interpretation (T-597): "Listen to the meeting in" the original or an interpreter's language, with "Balance volume". */}
        {interpreters.length > 0 && (myInterpreting.length > 0
          ? <>
            <p className="bc-call-interpreting" role="note">{t("call.interpreting", { from: languageName(myInterpreting[0]!.from, i18n.language), to: languageName(myInterpreting[0]!.to, i18n.language) })}</p>
            {/* Switching direction (T-598): the language I interpret into, one of my two. */}
            <label>{t("call.interpretInto")}
              <select value={myInterpreting[0]!.to} onChange={(e) => void callsApi.setInterpreting(callId, e.target.value).catch(() => undefined)}>
                {[myInterpreting[0]!.to, myInterpreting[0]!.from].sort().map((tag) => <option key={tag} value={tag}>{languageName(tag, i18n.language)}</option>)}
              </select></label></>
          : <><label>{t("call.listenIn")}
            <select value={listenable.includes(listen) ? listen : ""} onChange={(e) => { setListen(e.target.value); localStorage.setItem("bc.call.listen", e.target.value); }}>
              <option value="">{t("call.originalAudio")}</option>
              {listenable.map((tag) => <option key={tag} value={tag}>{languageName(tag, i18n.language)}</option>)}
            </select></label>
            {listenable.includes(listen) && <label>{t("call.balanceVolume")}<input type="range" min={0} max={1} step={0.05} value={balance}
              onChange={(e) => { const value = Number(e.target.value); setBalance(value); localStorage.setItem("bc.call.balance", String(value)); }} /></label>}</>)}
        {/* Spatial audio (T-587): kept for later calls too, as in Settings. */}
        <label><input type="checkbox" checked={spatialOn} onChange={(e) => { saveDevicePrefs({ spatialAudio: e.target.checked }); setSpatialOn(e.target.checked); }} />
          {t("devices.spatialAudio")}</label>
        <label><input type="checkbox" checked={videoFirst} onChange={(e) => {
          setVideoFirst(e.target.checked);
          if (e.target.checked) localStorage.setItem("bc.call.videoFirst", "on"); else localStorage.removeItem("bc.call.videoFirst");
        }} />{t("call.videoFirst")}</label>
        <label><input type="checkbox" checked={incomingOff} onChange={(e) => setIncomingOff(e.target.checked)} />{t("call.incomingVideoOff")}</label>
        <label>{t("call.perPage")}<select value={maxGrid} onChange={(e) => {
          const value = readMaxGridSize(e.target.value);
          setMaxGrid(value);
          setPage(0);
          if (value === "auto") localStorage.removeItem("bc.call.perPage"); else localStorage.setItem("bc.call.perPage", String(value));
        }}><option value="auto">{t("call.perPageAuto")}</option>
          {PAGE_SIZES.filter((size) => size !== LARGE_GALLERY || (!call?.endToEnd && (largeGallery || maxGrid === LARGE_GALLERY))).map((size) => <option key={size} value={size}>
          {size === LARGE_GALLERY ? t("call.largeGallery") : t("call.perPageCount", { count: size })}</option>)}</select></label>
        {conversationId && <label><input type="checkbox" checked={!bubbles} onChange={(e) => {
          setBubbles(!e.target.checked);
          if (e.target.checked) localStorage.setItem("bc.call.bubbles", "off"); else localStorage.removeItem("bc.call.bubbles");
        }} />{t("call.bubblesOff")}</label>}
      </div>}
      {local && snapshot.cameraOn && !hideSelf && !arrangement.tiles.includes(connection.selfId) && <div className={`bc-call-self${mirrored ? "" : " is-unmirrored"}`}><TrackVideo track={local} muted label={t("call.you")} />
        <TileReaction reactions={snapshot.reactions} participant={connection.selfId} branded={branded} />
        <div className="bc-call-tile-actions"><button type="button" aria-pressed={pinned === connection.selfId} aria-label={t(pinned === connection.selfId ? "call.unpinMe" : "call.pinMe")}
          onClick={() => setPinned((current) => (current === connection.selfId ? null : connection.selfId))}><PushpinOutlined aria-hidden="true" /></button></div></div>}
      {!snapshot.onHold && snapshot.audio.map((track) => <TrackAudio key={track.id} track={track} speaker={speaker} muted={speakerOff || spatial || rewound}
        volume={voiceVolume(snapshot.audioOwners?.get(track.id), interpreting, listen, balance, me)} />)}
      {/* A call only: in a meeting someone away on another call does not leave the others with music (T-926). */}
      {!meetingId && !snapshot.onHold && snapshot.participants.length > 0 && snapshot.participants.every((p) => snapshot.held.includes(p.id))
        // Music on hold unless the calling policy of everyone holding me turns it off (T-638).
        && snapshot.held.some((id) => !(call?.silentHold ?? []).some((userId) => userId.replace(/-/g, "") === id)) && <HoldTone />}
      <div className="bc-call-controls">
        {consent.prompt}
        {rewindable && <RewindBar parts={rewindable} at={rewoundAt} playing={replaying} onSeek={setRewoundAt} onPlaying={setReplaying} onLive={goLive} />}
        <button type="button" aria-pressed={!snapshot.micOn} disabled={!canMic && !consent.needed} title={canMic || consent.needed ? undefined : t("call.micLocked")}
          aria-label={!canMic && !consent.needed ? t("call.micLocked") : snapshot.micOn ? t("call.mute") : t("call.unmute")}
          onClick={() => consent.ask(() => connection.setMic(!snapshot.micOn))}>
          {snapshot.micOn ? <AudioOutlined aria-hidden="true" /> : <AudioMutedOutlined aria-hidden="true" />}
          {snapshot.micOn && <MicLevel subscribe={micLevel} />}
        </button>
        <span className="bc-call-device">
          <button type="button" className="bc-call-device-toggle" aria-expanded={deviceMenu === "audio"} aria-label={t("call.soundSettings")}
            onClick={() => setDeviceMenu((open) => open === "audio" ? null : "audio")}><DownOutlined aria-hidden="true" /></button>
          {deviceMenu === "audio" && <DeviceMenu kind="audio" speaker={speaker} onClose={() => setDeviceMenu(null)}
            onMicrophone={(deviceId) => void connection.useMicrophone?.(deviceId).catch(() => undefined)}
            onSpeaker={(deviceId) => { saveDevicePrefs({ speaker: deviceId }); setSpeaker(deviceId); }}
            musicMode={snapshot.musicMode === true} musicLocked={snapshot.sharingSound}
            onNoiseSuppression={(on) => void connection.setNoiseSuppression(on).catch(() => undefined)}
            onMusicMode={(on) => void connection.setMusicMode?.(on).catch(() => undefined)} />}
        </span>
        <button type="button" aria-pressed={!snapshot.cameraOn} disabled={!canCamera && !consent.needed} title={canCamera || consent.needed ? undefined : t("call.cameraLocked")}
          aria-label={!canCamera && !consent.needed ? t("call.cameraLocked") : snapshot.cameraOn ? t("call.cameraOff") : t("call.cameraOn")}
          onClick={() => consent.ask(() => void connection.setCamera(!snapshot.cameraOn).catch(() => undefined))}>
          <VideoCameraOutlined aria-hidden="true" />
        </button>
        <span className="bc-call-device">
          <button type="button" className="bc-call-device-toggle" aria-expanded={deviceMenu === "video"} aria-label={t("call.videoSettings")}
            onClick={() => setDeviceMenu((open) => open === "video" ? null : "video")}><DownOutlined aria-hidden="true" /></button>
          {deviceMenu === "video" && <DeviceMenu kind="video" preview={snapshot.cameraOn ? local : null} mirrored={mirrored} onClose={() => setDeviceMenu(null)}
            onCamera={(deviceId) => void connection.useCamera?.(deviceId).catch(() => undefined)}
            onTouch={(touch) => void connection.setTouch?.(touch).catch(() => undefined)} />}
        </span>
        {/* In the spotlight, I may leave it myself (T-680). */}
        {snapshot.spotlights.includes(connection.selfId) && <button type="button" className="bc-call-exit-spotlight" onClick={() => connection.setSpotlight(connection.selfId, false)}>
          <StarOutlined aria-hidden="true" /> {t("call.exitSpotlight")}</button>}
        {/* My own arrangement of the controls (T-603); someone else's call can be reported as suspicious (T-328). */}
        <ArrangedControls items={[
          ["share", (canShare || consent.needed) && "getDisplayMedia" in (navigator.mediaDevices ?? {}) && <button type="button" aria-pressed={snapshot.sharingScreen}
          aria-label={snapshot.sharingScreen ? t("call.stopSharing") : t("call.shareScreen")}
          onClick={() => consent.ask(() => void (snapshot.sharingScreen ? connection.stopSharing() : connection.shareScreen()).catch(() => undefined))}>
          <DesktopOutlined aria-hidden="true" />
        </button>],
          ["view", <button type="button" aria-pressed={viewing} aria-label={t("call.view")} onClick={() => setViewing((open) => !open)}>
          <AppstoreOutlined aria-hidden="true" /></button>],
          ["hand", (canRaise || handUp) && <button type="button" aria-pressed={handUp} aria-label={handUp ? t("call.lowerHand") : t("call.raiseHand")} title="Ctrl+Shift+K"
          onClick={() => connection.setHand(!handUp)}><span aria-hidden="true">✋</span></button>],
          ["react", canReact && <button type="button" aria-pressed={reacting} aria-label={t("call.reactions")} onClick={() => setReacting((open) => !open)}>
          <LikeOutlined aria-hidden="true" /></button>],
          // Microsoft Support "Put a call on hold in Microsoft Teams" (read 2026-12-22): "You won't see this option if you're in a scheduled
          // Teams meeting." (T-926); a meeting is held only by another call.
          ["hold", (!meetingId || snapshot.onHold) && <button type="button" aria-pressed={snapshot.onHold} aria-label={snapshot.onHold ? t("call.resume") : t("call.hold")}
          onClick={() => { connection.setHold(!snapshot.onHold); void callsApi.hold(callId, !snapshot.onHold).catch(() => undefined); }}><PauseCircleOutlined aria-hidden="true" /></button>],
          ["context", callContext && <button type="button" aria-pressed={showContext} aria-label={t("call.context")}
            onClick={() => setShowContext((open) => !open)}><ProfileOutlined aria-hidden="true" /></button>],
          // "Transfer now" (T-779): a one-on-one call with the other person in it.
          ["transfer", !meetingId && call?.oneOnOne && call.state === 1 && !call.parked && !call.endToEnd
            && call.participants.filter((p) => p.response === CallResponse.Joined).length === 2 && <button type="button" aria-pressed={transferring}
            aria-label={t("call.transfer")} onClick={() => setTransferring((open) => !open)}><SwapOutlined aria-hidden="true" /></button>],
          // "Consult" (T-838): check with someone first, by a call (this one goes on hold) or a chat.
          ["consult", !meetingId && call?.oneOnOne && call.state === 1 && !call.parked && !call.endToEnd
            && call.participants.filter((p) => p.response === CallResponse.Joined).length === 2 && <button type="button" aria-pressed={consulting}
            aria-label={t("call.consult")} onClick={() => setConsulting((open) => !open)}><CommentOutlined aria-hidden="true" /></button>],
          ["park", !meetingId && call && call.state === 1 && !call.parked && !call.endToEnd && <button type="button" aria-label={t("call.park")}
          onClick={() => void callsApi.park(callId).then((parked) => setParkCode(parked.code)).catch(() => undefined)}><HourglassOutlined aria-hidden="true" /></button>],
          ["lock", !meetingId && call && hasDelegates && <button type="button" aria-pressed={!!call.delegatesLocked}
          aria-label={t(call.delegatesLocked ? "call.unlockCall" : "call.lockCall")}
          onClick={() => void callsApi.setDelegatesLocked(callId, !call.delegatesLocked).catch(() => undefined)}><LockOutlined aria-hidden="true" /></button>],
          // CART captions (T-793): "select More actions > Turn on live captions".
          ["captions", cartCaptions && <button type="button" aria-pressed={captionsOn} aria-label={t(captionsOn ? "call.captionsOff" : "call.captionsOn")}
            onClick={() => setCaptionsOn((on) => !on)}><FontSizeOutlined aria-hidden="true" /></button>],
          ["rtt", !call?.endToEnd && (rttOn || canRtt) && <button type="button" aria-pressed={rttOn && rttOpen} aria-label={t(rttOn ? "call.rtt" : "call.rttTurnOn")}
          onClick={() => { if (rttOn) setRttOpen((open) => !open); else if (window.confirm(t("call.rttConfirm"))) connection.turnOnRtt(); }}>
          <span aria-hidden="true" className="bc-call-rtt-label">{t("call.rttShort")}</span></button>],
          ["comments", (canComment || (snapshot.comments?.length ?? 0) > 0) && <button type="button" aria-pressed={commentsOpen}
          aria-label={t("call.comments")} onClick={() => setCommentsOpen((open) => !open)}><CommentOutlined aria-hidden="true" /></button>],
          ["polls", townHallPolls.length > 0 && <button type="button" aria-pressed={pollsOpen} aria-label={t("townHall.polls")}
          onClick={() => setPollsOpen((open) => !open)}><BarChartOutlined aria-hidden="true" /></button>],
          ["chat", (guestChats || conversationId && !fullMeeting) && <button type="button" aria-pressed={chatting} aria-label={t(chatNews ? "call.chatNews" : "call.chat")} onClick={() => setChatting((open) => !open)}>
            {chatNews && <span className="bc-call-chat-news" />}
          <MessageOutlined aria-hidden="true" />
        </button>],
          ["breakout", breakoutMeeting && !townHall && !call?.endToEnd && managesRooms && onSwitch && call && <button type="button" aria-pressed={breaking} aria-label={t("breakout.title")}
          onClick={() => setBreaking((open) => !open)}><ApartmentOutlined aria-hidden="true" /></button>],
          ["options", meetingId && runsMeeting(role) && <button type="button" aria-pressed={optionsOf !== null} aria-label={t("call.meetingOptions")}
          onClick={openOptions}><SettingOutlined aria-hidden="true" /></button>],
          ["choose", choosable && <button type="button" aria-pressed={choosing} aria-label={t("breakout.chooseTitle")}
          onClick={() => setChoosing((open) => !open)}><ApartmentOutlined aria-hidden="true" /></button>],
          ["record", call && !call.endToEnd && (call.recording ? mayStopRecording : recordAllowed && mayRecord) && <button type="button" aria-pressed={!!call.recording}
          aria-label={t(call.recording ? "recording.stop" : "recording.start")}
          aria-expanded={call.recording ? undefined : choosingRecord}
          onClick={() => { if (call.recording) setRecordingOn(false); else setChoosingRecord((open) => !open); }}><VideoCameraAddOutlined aria-hidden="true" /></button>],
          ["timer", meetingId && mayTime && <button type="button" aria-pressed={timing} aria-label={t("call.timer.title")} onClick={() => setTiming((open) => !open)}>
          <FieldTimeOutlined aria-hidden="true" /></button>],
          ["notes", meetingId && <button type="button" aria-pressed={noting} aria-label={t("meetingNotes.title")} onClick={() => setNoting((open) => !open)}>
          <FileTextOutlined aria-hidden="true" /></button>],
          ["health", <button type="button" aria-pressed={healthOpen} aria-label={t("health.title")} onClick={() => setHealthOpen((open) => !open)}>
          <DashboardOutlined aria-hidden="true" /></button>],
          ["apps", meetingId && conversationId && <button type="button" aria-pressed={appsOpen} aria-label={t("call.apps")} onClick={() => setAppsOpen((open) => !open)}>
          <AppstoreAddOutlined aria-hidden="true" /></button>],
          ["qa", meetingId && <button type="button" aria-pressed={asking} aria-label={t("qa.title")} onClick={() => setAsking((open) => !open)}>
          <QuestionCircleOutlined aria-hidden="true" /></button>],
          ["people", role !== null && call && <button type="button" aria-pressed={listing} aria-label={t("call.people")} onClick={() => setListing((open) => !open)}>
          <TeamOutlined aria-hidden="true" /></button>],
          ["onTop", canStayOnTop() && <button type="button" aria-pressed={top.child !== null} aria-label={t("call.stayOnTop")} title={t("call.stayOnTop")}
            onClick={() => { if (top.child) top.close(); else void top.open(); }}><PushpinOutlined aria-hidden="true" /></button>],
          ["restart", townHall && meetingId && !greenRoom && (runsMeeting(role) || producer) && <button type="button" aria-label={t("townHall.restart")}
          onClick={() => { if (window.confirm(t("townHall.restartConfirm"))) void townHallsApi.restart(meetingId).then(() => setGreenRoom(true)).catch(() => undefined); }}>
          <ReloadOutlined aria-hidden="true" /></button>],
          ["endAll", (runsMeeting(role) || producer) && <button type="button" className="bc-call-hangup" aria-label={t("call.endForEveryone")}
          onClick={() => { if (window.confirm(t("call.endConfirm"))) void callsApi.end(callId).catch(() => undefined); }}>
          <StopOutlined aria-hidden="true" /></button>],
          ["report", call && me && (meetingId ? reportMeeting : call.startedBy !== me) && <ReportMessage call
            people={meetingId ? call.participants.filter((p) => p.userId !== me && p.response === CallResponse.Joined && p.displayName)
              .map((p) => ({ userId: p.userId, displayName: p.displayName! })) : []}
            onReport={(reason, note, participantIds) => messageReportsApi.reportCall(callId, reason, note, participantIds)} />],
          ["add", !(call?.endToEnd && !meetingId) && <button type="button" aria-pressed={adding} aria-label={t("call.addPeople")} onClick={() => setAdding((open) => !open)}><UserAddOutlined aria-hidden="true" /></button>],
          // Leave on all my devices (T-718): this one and any other I joined on.
          ["leaveAll", <button type="button" aria-label={t("call.leaveAllDevices")} title={t("call.leaveAllDevices")}
            onClick={() => { connection.leaveEverywhere(); onHangUp(); }}><LogoutOutlined aria-hidden="true" /></button>],
        ]} />
        <button type="button" className="bc-call-minimize" aria-label={t("call.minimize")} title={t("call.minimize")} onClick={minimize}>
          <ShrinkOutlined aria-hidden="true" /></button>
        <button type="button" className="bc-call-hangup" aria-label={t("call.hangUp")} onClick={onHangUp}><PhoneOutlined aria-hidden="true" /></button>
      </div>
      {/* T-719: "meeting attendees are informed ... that they're joining in view-only mode." */}
      {fullMeeting && <p className="bc-call-role" role="status">{t("call.viewOnly")}</p>}
      {/* "the meeting organizer and presenters see a banner informing them that new attendees might join as view-only attendees" (T-722). */}
      {!fullMeeting && call?.atCapacity && (runsMeeting(role) || role === CallRole.Presenter)
        && <p className="bc-call-role" role="status">{t("call.atCapacity")}</p>}
      {role !== null && <p className="bc-call-role">{t(role === CallRole.Organizer ? "call.roleOrganizer" : role === CallRole.CoOrganizer ? "call.roleCoOrganizer"
        : role === CallRole.Presenter ? "call.rolePresenter" : "call.roleAttendee")}</p>}
      {admits && call && !listing && !lobbyMuted && <Lobby call={call} onView={() => setListing(true)} onMute={() => setLobbyMuted(true)}
        chat={runsMeeting(role) && lobbyChat} />}
      {listing && call && <People call={call} me={me} role={role} admits={admits} lobbyChat={lobbyChat} managesView={manages} meetingId={meetingId} event={townHall} inRoom={[...snapshot.participants.map((p) => p.id), (me ?? "").replace(/-/g, "")]}
        snapshot={snapshot} connection={connection} />}
      <div className="bc-call-reactions" aria-live="polite">
        {snapshot.reactions.map((r) => {
          const name = r.participant === connection.selfId ? t("call.you") : snapshot.participants.find((p) => p.id === r.participant)?.name ?? "";
          return <span key={r.key} className="bc-call-reaction" style={{ insetInlineStart: `${10 + (r.key * 37) % 80}%` }}>
            {REACTION_GLYPH[r.reaction] ? <span aria-hidden="true">{REACTION_GLYPH[r.reaction]}</span>
              : <BrandedGlyph reaction={branded.find((b) => b.key === r.reaction)} />}<small>{name}</small>
            <span className="bc-visually-hidden">{REACTION_GLYPH[r.reaction] ? t(`call.reaction_${r.reaction}`)
              : t("call.reactionBranded", { name: branded.find((b) => b.key === r.reaction)?.name ?? "" })}</span>
          </span>;
        })}
      </div>
      {reacting && canReact && <div className="bc-call-reaction-bar" role="toolbar" aria-label={t("call.reactions")}>
        {REACTIONS.map((r) => <button key={r} type="button" aria-label={t(`call.reaction_${r}`)} onClick={() => connection.react(r)}>{REACTION_GLYPH[r]}</button>)}
        {/* The organisation's branded reactions, "alongside the regular" ones (T-341). */}
        {branded.map((b) => <button key={b.key} type="button" className="bc-call-reaction-branded" aria-label={t("call.reactionBranded", { name: b.name })}
          onClick={() => connection.react(b.key)}><img src={b.image} alt="" /></button>)}
      </div>}
      {audioOnly && <div className="bc-call-notice" role="status"><span>{t("call.audioOnlyCapture")}</span></div>}
      {noVideo && !audioOnly && <div className="bc-call-notice" role="status"><span>{t("call.noVideoPolicy")}</span></div>}
      {snapshot.shareTakenBy && !snapshot.sharingScreen && <div className="bc-call-notice" role="status">
        <span>{t("call.shareTakenOver", { name: snapshot.participants.find((p) => p.id === snapshot.shareTakenBy)?.name || t("qa.someone") })}</span>
        <button type="button" onClick={() => connection.dismissShareTaken()}>{t("call.dismiss")}</button>
      </div>}
      {noAudio && <div className="bc-call-notice" role="status"><span>{t("call.noAudioPolicy")}</span></div>}
      {parkCode && <div className="bc-call-notice" role="status">
        <span>{t("call.parkedCode", { code: parkCode })}</span>
        <button type="button" onClick={() => void navigator.clipboard?.writeText(parkCode).catch(() => undefined)}>{t("call.copyParkCode")}</button>
      </div>}
      {/* Parked by someone else (T-535): wait, with the hold tone, for someone to pick it up. */}
      {call?.parked && !parkCode && <><div className="bc-call-notice" role="status"><span>{t("call.parkedWaiting")}</span></div><HoldTone /></>}
      {greenRoom && <div className="bc-call-notice bc-call-greenroom" role="status">
        <span>{t(meetingGreenRoom ? "call.greenRoom" : "townHall.greenRoom")}</span>
        {!meetingGreenRoom && <small>{t("townHall.rewindNote")}</small>}
        <button type="button" className="bc-primary" onClick={startTownHall}>{t(meetingGreenRoom ? "call.startMeeting" : "townHall.start")}</button>
        {startFailed && <span role="alert">{t(meetingGreenRoom ? "call.startMeetingFailed" : "townHall.startFailed")}</span>}
      </div>}
      {manages && previewing && draft !== null && <div className="bc-call-notice" role="status">
        <span>{t("townHall.previewCount", { count: draft.length })}</span>
        <button type="button" className="bc-primary" onClick={() => { connection.setOnScreen(draft); setDraft(null); }}>{t("townHall.sendLive")}</button>
        <button type="button" onClick={() => setDraft(null)}>{t("townHall.discardPreview")}</button>
      </div>}
      {manages && snapshot.onScreen !== null && <div className="bc-call-notice" role="status">
        <span>{t("townHall.onScreenCount", { count: snapshot.onScreen.length })}</span>
        <button type="button" onClick={() => connection.setOnScreen(null)}>{t("townHall.showEveryone")}</button>
      </div>}
      {meetingEnd.shown && <div className="bc-call-notice" role="status">
        <span>{t("call.meetingEndsSoon", { minutes: String(meetingEnd.minutes) })}</span>
        <button type="button" onClick={meetingEnd.dismiss}>{t("call.dismiss")}</button>
      </div>}
      <p className="bc-visually-hidden" aria-live="polite" data-testid="hands-said">{handsSaid}</p>
      {speakerOff && <div className="bc-call-notice" role="status">
        <span>{t("call.speakerIsOff")}</span>
        <button type="button" onClick={() => setSpeakerOff(false)}>{t("call.speakerOn")}</button>
      </div>}
      {lowering && <div className="bc-call-notice" role="status">
        <span>{t("call.handLowering")}</span>
        <button type="button" onClick={() => setHandKept(true)}>{t("call.keepHandRaised")}</button>
      </div>}
      {snapshot.mutedByOthers && <p className="bc-call-notice" role="status">{t("call.mutedByOthers")}</p>}
      {cartCaptions && captionsOn && <CartCaptions callId={callId} listen={connection.onCaption} />}
      {/* "a shield with a lock in the top left corner"; "Point to the shield … security code" (T-790). */}
      {call?.endToEnd && <div className="bc-call-e2ee">
        <button type="button" aria-expanded={showCode} aria-label={t("call.e2eeShield")} title={meetingId ? t("call.e2eeMeeting") : snapshot.e2eeCode ? t("call.e2eeCode", { code: snapshot.e2eeCode }) : t("call.e2eeWaiting")}
          onClick={() => setShowCode((open) => !open)}><SafetyCertificateOutlined aria-hidden="true" /></button>
        {showCode && <p role="status">{meetingId ? t("call.e2eeMeeting") : snapshot.e2eeCode ? <>{t("call.e2eeCompare")} <strong>{snapshot.e2eeCode}</strong></> : t("call.e2eeWaiting")}</p>}
      </div>}
      {(call?.recording || snapshot.recording) && <p className="bc-call-recording" role="status"><span aria-hidden="true" />{t("recording.banner")}</p>}
      {snapshot.talkingWhileMuted && !snapshot.mutedByOthers && <p className="bc-call-notice" role="status">{t("call.talkingWhileMuted")}</p>}
      {snapshot.deviceProblem && <p className="bc-call-error-inline" role="alert">{t(snapshot.deviceProblem === "microphone" ? "call.micStopped" : "call.cameraStopped")}</p>}
      {/* The microphone or camera did not open (BUG-335): I am in all the same, and may try again. */}
      <DeviceTroubles mic={canMic ? snapshot.micTrouble : null} camera={canCamera ? snapshot.cameraTrouble : null} onClose={() => connection.dismissTrouble()}
        onRetry={() => { if (snapshot.micTrouble && canMic) connection.setMic(true); if (snapshot.cameraTrouble && canCamera) void connection.setCamera(true); }} />
      {/* A weak network for a while (T-342): say so, and offer to turn the camera off while it is on. */}
      {weakNetwork.shown && <div className="bc-call-notice" role="status">
        <span>{t(snapshot.cameraOn && canCamera ? "call.weakNetworkVideo" : "call.weakNetwork")}</span>
        {snapshot.cameraOn && canCamera && <button type="button" onClick={() => { void connection.setCamera(false).catch(() => undefined); weakNetwork.dismiss(); }}>
          {t("call.cameraOff")}</button>}
        <button type="button" onClick={weakNetwork.dismiss}>{t("call.dismiss")}</button>
      </div>}
      {linkQuality && <p className={`bc-call-quality bc-call-quality-${linkQuality}`} role="status"
        aria-label={t("call.quality", { quality: t(`call.quality_${linkQuality}`) })}>
        <span aria-hidden="true" /><span aria-hidden="true" /><span aria-hidden="true" />
        {linkQuality !== "good" && <small>{t(`call.quality_${linkQuality}`)}</small>}
      </p>}
      {optionsOf && <div className="bc-call-options"><MeetingOptionsDialog meeting={optionsOf} me={me}
        onClose={() => { setOptionsOf(null); setOptionsRead((n) => n + 1); }} /></div>}
      {breaking && breakoutMeeting && call && onSwitch && <BreakoutPanel meetingId={breakoutMeeting} call={call} inConversation={call.conversationId}
        onSwitch={(conversationId, toMain) => onSwitch(conversationId, toMain ? null : breakoutMeeting)}
        onClose={() => setBreaking(false)} organizer={runsMeeting(role)} />}
      {choosing && choosable && <BreakoutChooser state={choosable} onChosen={() => setChoosing(false)} onClose={() => setChoosing(false)} />}
      {healthOpen && <CallHealthPanel connection={connection} snapshot={snapshot} onClose={() => setHealthOpen(false)} />}
      {appsOpen && meetingId && conversationId && <MeetingAppsPanel conversationId={conversationId} onClose={() => setAppsOpen(false)} />}
      {noting && meetingId && <MeetingNotesPanel meetingId={meetingId} call={call} onClose={() => setNoting(false)} />}
      {asking && meetingId && <QaPanel meetingId={meetingId} organizer={runsMeeting(role)} presenter={role === CallRole.Presenter} onClose={() => setAsking(false)} />}
      {rttOn && rttOpen && <RttPanel feed={snapshot.rttFeed ?? []} drafts={snapshot.rttDrafts ?? {}} participants={snapshot.participants}
        selfId={connection.selfId} canType={canRtt} onType={(text, done) => connection.typeRtt(text, done)} onClose={() => setRttOpen(false)} />}
      {pollsOpen && townHallPolls.length > 0 && <TownHallPollsPanel polls={townHallPolls} onClose={() => setPollsOpen(false)} />}
      {commentsOpen && <CommentsPanel comments={snapshot.comments ?? []} selfId={connection.selfId} canWrite={canComment}
        onSend={(text) => connection.comment(text)} onClose={() => setCommentsOpen(false)} />}
      {guestChats && <GuestChat code={guestCode} hostId={chatHost} callId={callId} open={chatting} onClose={() => setChatting(false)} onNews={() => setChatNews(true)}
        onOff={() => { setGuestChatOff(true); setChatting(false); }} />}
      {!chatting && bubbles && conversationId && <ChatBubbles conversationId={conversationId} me={me} onOpen={() => setChatting(true)} />}
      {chatting && conversationId && <CallChat conversationId={conversationId} meetingId={meetingId} runsMeeting={runsMeeting(role)} onClose={() => setChatting(false)}
        people={(call?.participants ?? []).filter((p) => p.userId !== me && p.response === CallResponse.Joined && p.displayName)
          .map((p) => ({ userId: p.userId, displayName: p.displayName! }))} sideChats={sideChats}
        canPoll={role === null || runsMeeting(role) || role === CallRole.Presenter} />}
      {adding && <AddPeople callId={callId} inCall={snapshot.participants.map((p) => p.id)} onClose={() => setAdding(false)} />}
      {showContext && callContext && <aside className="bc-call-context" aria-label={t("call.context")}>
        <h2>{callContext.topic}</h2>
        {callContext.summary && <p>{callContext.summary}</p>}
        <p className="bc-call-context-from">{t("call.contextFrom", { name: callContext.fromName })}</p>
        <button type="button" onClick={() => setShowContext(false)}>{t("call.dismiss")}</button>
      </aside>}
      {transferring && <AddPeople callId={callId} inCall={(call?.participants ?? []).map((p) => p.userId)} onClose={() => setTransferring(false)}
        onTransferred={() => { setTransferring(false); onHangUp(); }} />}
      {consulting && <Consult inCall={(call?.participants ?? []).map((p) => p.userId)} onClose={() => setConsulting(false)}
        onCall={(conversationId) => void calls.start(conversationId, false)} />}
      {snapshot.error && <p className="bc-call-error-inline" role="alert">{snapshot.error}</p>}
      {choosingRecord && !call?.recording && <div className="bc-call-record-choice" role="dialog" aria-label={t("recording.choose")}>
        <label>{t("recording.what")}<select value={recordAudioOnly ? "audio" : "all"} onChange={(e) => setRecordAudioOnly(e.target.value === "audio")}>
          <option value="all">{t("recording.audioAndVideo")}</option>
          <option value="audio">{t("recording.audioOnly")}</option>
        </select></label>
        <button type="button" onClick={() => setChoosingRecord(false)}>{t("call.dismiss")}</button>
        <button type="button" className="bc-primary" onClick={() => { setChoosingRecord(false); setRecordingOn(true, recordAudioOnly); }}>{t("recording.confirm")}</button>
      </div>}
      {recordingError && <p className="bc-call-error-inline" role="alert">{t(recordingError)}</p>}
    </section>
  );
}
