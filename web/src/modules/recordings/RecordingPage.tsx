import { DownloadOutlined, PauseOutlined, CaretRightOutlined } from "@ant-design/icons";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useMemo, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { useParams } from "react-router-dom";
import { ApiError, request } from "../../api/client";
import { config } from "../../config";
import { callDuration } from "../../media/duration";
import type { Person } from "../../api/types";
import { PeoplePicker } from "../chat/ChatPeople";
import { SharedWith, type SharedPerson } from "../chat/SharedWith";
import "./RecordingPage.css";

interface RecordedStream { id: string; kind: "audio" | "camera" | "screen"; participant: string; file: string; offsetMs: number; durationMs: number; frames: number }
/** The call's events on the recording's timeline: who became the most prominent voice, who is sharing a screen. */
export interface RecordedEvent { atMs: number; type: "speaker" | "screens" | string; participant?: string; participants?: string[] }
interface Recording {
  id: string; callId: string; conversationId: string; status: number; startedAt: string; endedAt: string | null; durationMs: number;
  /** When it expires (meeting policy); null: never. */
  expiresAt?: string | null;
  /** The meeting's sensitivity label when recording started (T-612). */
  label?: string | null;
  /** False: a channel meeting's recording the reader may watch but not save (T-669). */
  downloadable?: boolean;
  /** Whether I may change when it expires (T-871). */
  managesExpiry?: boolean;
  /** Recorded as audio only (T-885). */
  audioOnly?: boolean;
  /** In the recycle bin since (T-884). */
  trashedAt?: string | null;
  manifest: { version?: number; durationMs?: number; streams?: RecordedStream[]; events?: RecordedEvent[] };
}
type Layout = "grid" | "speaker";

/** Recording states as numbered by the server. */
const Ready = 2;
const Expired = 4;
const Deleted = 5;
const Trashed = 6;
/** Days a deleted recording stays restorable (T-884), as the server keeps it. */
const TRASH_DAYS = 30;
// An expired recording's owner can recover it for this long (T-886).
const EXPIRED_RECOVERY_DAYS = 90;
const SPEEDS = [0.5, 1, 1.5, 2] as const;

/** Where a recorded stream should be at a time on the recording's timeline, or null while it has not started or has ended. */
export function streamTime(stream: Pick<RecordedStream, "offsetMs" | "durationMs">, timelineMs: number): number | null {
  const at = timelineMs - stream.offsetMs;
  return at < 0 || at > stream.durationMs ? null : at / 1000;
}

/** Who was speaking at a time: the latest speaker event up to it, or null before the first. */
export function speakerAt(events: readonly RecordedEvent[], timelineMs: number): string | null {
  let who: string | null = null;
  for (const e of events) {
    if (e.atMs > timelineMs) break;
    if (e.type === "speaker" && e.participant) who = e.participant;
  }
  return who;
}

/** Who was sharing a screen at a time: the latest screens event up to it; null when the recording has no such events. */
export function sharingAt(events: readonly RecordedEvent[], timelineMs: number): string[] | null {
  let who: string[] | null = events.some((e) => e.type === "screens") ? [] : null;
  for (const e of events) {
    if (e.atMs > timelineMs) break;
    if (e.type === "screens") who = e.participants ?? [];
  }
  return who;
}

/**
 * The recording player (T-175, spec §6.7): every person's camera, shared screen and voice from their own files, played
 * together on one timeline (each file starts at its offset in the manifest), with seeking, speeds and each stream to
 * download. The layout follows the call's events: a shared screen is large while it was being shared, the person speaking
 * is outlined (grid) or large (speaker layout). Streams are kept within 0.3 s of the timeline.
 */
/** Where a recording comes from other than a chat member's own: a webinar registrant's link (T-654). */
export interface RecordingSource { key: string; url: string; fileUrl: (file: string) => string }

export default function RecordingPage({ source }: { source?: RecordingSource } = {}) {
  const { t, i18n } = useTranslation();
  const { id = "" } = useParams();
  const recording = useQuery({ queryKey: ["recording", source?.key ?? id], queryFn: () => request<Recording>("GET", source?.url ?? `/api/v1/recordings/${id}`),
    retry: false });
  const streams = useMemo(() => recording.data?.manifest.streams ?? [], [recording.data]);
  const total = recording.data?.manifest.durationMs ?? recording.data?.durationMs ?? 0;
  const [time, setTime] = useState(0);
  const [playing, setPlaying] = useState(false);
  const [speed, setSpeed] = useState(1);
  const [layout, setLayout] = useState<Layout>("grid");
  const events = useMemo(() => [...(recording.data?.manifest.events ?? [])].sort((a, b) => a.atMs - b.atMs), [recording.data]);
  const elements = useRef(new Map<string, HTMLMediaElement>());
  const clock = useRef({ at: 0, from: 0 });

  // Same origin (config.ts): the session cookie goes with the media elements' requests.
  const fileUrl = (file: string) => `${config().apiUrl}${source ? source.fileUrl(file) : `/api/v1/recordings/${id}/files/${encodeURIComponent(file)}`}`;

  // The timeline runs on the page's clock; every element follows it.
  useEffect(() => {
    if (!playing) return;
    clock.current = { at: performance.now(), from: time };
    let frame = 0;
    const tick = () => {
      const next = Math.min(total, clock.current.from + (performance.now() - clock.current.at) * speed);
      setTime(next);
      if (next >= total) setPlaying(false);
      else frame = requestAnimationFrame(tick);
    };
    frame = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(frame);
    // The clock restarts from where it is when playing or the speed changes.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [playing, speed, total]);

  useEffect(() => {
    for (const stream of streams) {
      const el = elements.current.get(stream.id);
      if (!el) continue;
      const at = streamTime(stream, time);
      el.playbackRate = speed;
      if (at === null) {
        if (!el.paused) el.pause();
        continue;
      }
      if (Math.abs(el.currentTime - at) > 0.3) el.currentTime = at;
      if (playing && el.paused) void el.play().catch(() => undefined);
      if (!playing && !el.paused) el.pause();
    }
  }, [time, playing, speed, streams]);

  // Kept to some people by the meeting's options (T-372), or a guest it was not shared with (T-888): the API says so.
  if (recording.isError) return <section className="bc-recording"><h1>{recording.error instanceof ApiError && (recording.error.code === "recording_access_forbidden" || recording.error.code === "recording_guest_not_shared")
    ? recording.error.title : t("recording.notFound")}</h1></section>;
  const r = recording.data;
  if (!r) return <section className="bc-recording"><p>{t("app.loading")}</p></section>;
  if (r.status === Deleted) return <section className="bc-recording"><h1>{t("recording.title")}</h1><p>{t("recording.deleted")}</p></section>;
  // In the recycle bin (T-884): only those who manage it get it so; they restore it.
  if (r.status === Trashed) return <section className="bc-recording"><h1>{t("recording.title")}</h1>
    <p>{t("recording.inBin", { date: new Intl.DateTimeFormat(i18n.language, { dateStyle: "long" })
      .format(new Date(new Date(r.trashedAt ?? Date.now()).getTime() + TRASH_DAYS * 86_400_000)) })}</p>
    <RecordingBinButton id={r.id} restore queryKey={["recording", source?.key ?? id]} /></section>;
  // Expired, its files kept 90 days (T-886; Microsoft Support "Start, stop, and find meeting recordings in Microsoft Teams", read 2026-12-21:
  // "they'll have up to 90 days to recover it from the recycle bin"): those who manage it recover it.
  if (r.status === Expired && r.trashedAt && r.managesExpiry) return <section className="bc-recording"><h1>{t("recording.title")}</h1>
    <p>{t("recording.expiredRecoverable", { date: new Intl.DateTimeFormat(i18n.language, { dateStyle: "long" })
      .format(new Date(new Date(r.trashedAt).getTime() + EXPIRED_RECOVERY_DAYS * 86_400_000)) })}</p>
    <RecordingBinButton id={r.id} restore queryKey={["recording", source?.key ?? id]} /></section>;
  if (r.status === Expired) return <section className="bc-recording"><h1>{t("recording.title")}</h1><p>{t("recording.expired")}</p></section>;
  if (r.status !== Ready) return <section className="bc-recording"><h1>{t("recording.title")}</h1><p>{t("recording.notReady")}</p></section>;

  const visible = streams.filter((s) => s.kind !== "audio");
  const sharing = sharingAt(events, time);
  const shown = (s: RecordedStream) => s.kind !== "screen" || (streamTime(s, time) !== null && (sharing === null || sharing.includes(s.participant)));
  const screen = visible.find((s) => s.kind === "screen" && shown(s));
  const speaker = speakerAt(events, time);
  const large = screen ?? (layout === "speaker" ? visible.find((s) => s.kind === "camera" && s.participant === speaker) : undefined);
  const when = new Intl.DateTimeFormat(i18n.language, { dateStyle: "full", timeStyle: "short" }).format(new Date(r.startedAt));
  const seek = (ms: number) => { setTime(ms); clock.current = { at: performance.now(), from: ms }; };

  return (
    <section className="bc-recording" aria-label={t("recording.title")}>
      <header>
        <h1>{t("recording.title")}</h1>
        <p>{when} · {callDuration(Math.round(total / 1000))}
          {r.expiresAt && <> · {t("recording.expiresOn", { date: new Intl.DateTimeFormat(i18n.language, { dateStyle: "long" }).format(new Date(r.expiresAt)) })}</>}
          {!r.expiresAt && r.managesExpiry && <> · {t("recording.noExpiry")}</>}
          {r.audioOnly && <> · {t("recording.audioOnlyNote")}</>}
          {r.label && <> · <span className="bc-recording-label">{t("call.sensitivity", { name: r.label })}</span></>}</p>
        {r.managesExpiry && <RecordingExpiry id={r.id} expiresAt={r.expiresAt ?? null} queryKey={["recording", source?.key ?? id]} />}
        {r.managesExpiry && <RecordingShare id={r.id} />}
        {r.managesExpiry && <RecordingBinButton id={r.id} restore={false} queryKey={["recording", source?.key ?? id]} />}
        <CopyRecordingLink id={id} />
      </header>
      <div className={`bc-recording-stage${large ? " has-large" : ""}`}>
        {visible.map((s) => (
          <figure key={s.id} className={[s === large ? "is-large" : "", s.kind === "camera" && s.participant === speaker ? "is-speaking" : ""].join(" ").trim()}
            hidden={!shown(s)}>
            <video ref={(el) => { if (el) elements.current.set(s.id, el); else elements.current.delete(s.id); }} src={fileUrl(s.file)} muted playsInline
              preload="auto" aria-label={t(s.kind === "screen" ? "recording.screen" : "recording.camera")} />
            <figcaption>{t(s.kind === "screen" ? "recording.screen" : "recording.camera")}</figcaption>
          </figure>
        ))}
        {streams.filter((s) => s.kind === "audio").map((s) => (
          <audio key={s.id} ref={(el) => { if (el) elements.current.set(s.id, el); else elements.current.delete(s.id); }} src={fileUrl(s.file)} preload="auto" />
        ))}
      </div>
      <div className="bc-recording-controls">
        <button type="button" aria-label={t(playing ? "recording.pause" : "recording.play")} onClick={() => { if (time >= total) seek(0); setPlaying((p) => !p); }}>
          {playing ? <PauseOutlined aria-hidden="true" /> : <CaretRightOutlined aria-hidden="true" />}
        </button>
        <span>{callDuration(Math.floor(time / 1000))}</span>
        <input type="range" min={0} max={Math.max(1, total)} step={100} value={time} aria-label={t("recording.position")}
          onChange={(e) => seek(Number(e.target.value))} />
        <span>{callDuration(Math.round(total / 1000))}</span>
        <label>{t("recording.layout")}
          <select value={layout} onChange={(e) => setLayout(e.target.value as Layout)}>
            <option value="grid">{t("recording.layoutGrid")}</option>
            <option value="speaker">{t("recording.layoutSpeaker")}</option>
          </select>
        </label>
        <label>{t("recording.speed")}
          <select value={speed} onChange={(e) => setSpeed(Number(e.target.value))}>
            {SPEEDS.map((s) => <option key={s} value={s}>{s}×</option>)}
          </select>
        </label>
      </div>
      {recording.data?.downloadable === false && <p className="bc-recording-note">{t("recording.viewOnly")}</p>}
      {recording.data?.downloadable !== false && <details className="bc-recording-files">
        <summary>{t("recording.files")}</summary>
        <ul>
          {streams.map((s) => (
            <li key={s.id}><a href={source ? fileUrl(s.file) : `${fileUrl(s.file)}?download=true`} download={s.file}><DownloadOutlined aria-hidden="true" /> {t(`recording.kind_${s.kind}`)} · {s.file}</a>
              {" "}<small>{callDuration(Math.round(s.durationMs / 1000))}</small></li>
          ))}
        </ul>
      </details>}
    </section>
  );
}

/**
 * "Copy link" (T-701; Microsoft Support "Play, share, and download meeting recordings in Microsoft Teams", read 2026-12-15: "Hover over
 * the recording you want to share and select More options > Copy link."): this page's address; who may open it is the meeting's own
 * rule (T-372), checked when the link is opened.
 */
function CopyRecordingLink({ id }: { id: string }) {
  const { t } = useTranslation();
  const [state, setState] = useState<"idle" | "copied" | "failed">("idle");
  useEffect(() => {
    if (state === "idle") return;
    const timer = window.setTimeout(() => setState("idle"), 3000);
    return () => window.clearTimeout(timer);
  }, [state]);
  const copy = () => {
    const write = navigator.clipboard?.writeText(`${window.location.origin}/recordings/${encodeURIComponent(id)}`);
    if (!write) { setState("failed"); return; }
    void write.then(() => setState("copied"), () => setState("failed"));
  };
  return <p className="bc-recording-link">
    <button type="button" onClick={copy}>{t("recording.copyLink")}</button>
    {state !== "idle" && <span role="status">{t(state === "copied" ? "recording.linkCopied" : "recording.linkCopyFailed")}</span>}
  </p>;
}

const EXTEND_DAYS = [30, 60, 90, 180] as const;

/**
 * When the recording expires (T-871): "unless you extend them" — by a length of time from its current expiry, "Select a date", or
 * "Remove expiration".
 */
function RecordingExpiry({ id, expiresAt, queryKey }: { id: string; expiresAt: string | null; queryKey: unknown[] }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [error, setError] = useState<string | null>(null);
  const [date, setDate] = useState("");
  const save = (at: Date | null) => {
    setError(null);
    void request<Recording>("PUT", `/api/v1/recordings/${id}/expiry`, { expiresAt: at?.toISOString() ?? null })
      .then((saved) => { queryClient.setQueryData(queryKey, saved); setDate(""); })
      .catch((e: unknown) => setError(e instanceof ApiError && e.title ? e.title : t("recording.expiryFailed")));
  };
  const from = expiresAt ? Math.max(new Date(expiresAt).getTime(), Date.now()) : Date.now();
  const tomorrow = new Date(Date.now() + 86_400_000).toISOString().slice(0, 10);
  return <div className="bc-recording-expiry" role="group" aria-label={t("recording.expiry")}>
    <label>{t("recording.extendBy")}<select value="" onChange={(e) => { if (e.target.value) save(new Date(from + Number(e.target.value) * 86_400_000)); }}>
      <option value="">{t("recording.extendChoose")}</option>
      {EXTEND_DAYS.map((d) => <option key={d} value={d}>{t("recording.extendDays", { count: d })}</option>)}
    </select></label>
    <label>{t("recording.expiryDate")}<input type="date" min={tomorrow} value={date} onChange={(e) => setDate(e.target.value)} /></label>
    <button type="button" disabled={!date} onClick={() => save(new Date(`${date}T23:59:00`))}>{t("recording.setExpiry")}</button>
    {expiresAt && <button type="button" onClick={() => save(null)}>{t("recording.removeExpiry")}</button>}
    {error && <p role="alert">{error}</p>}
  </div>;
}

const searchPeople = (query: string) => request<Person[]>("GET", `/api/v1/people?q=${encodeURIComponent(query)}`);

/**
 * Share the recording with people (T-883; Microsoft Support "Play, share, and download meeting recordings in Microsoft Teams", read
 * 2026-12-21: "If you organized the meeting, you can share the recording with people who weren't invited to the meeting"): for whoever
 * manages it; the people watch it from the activity entry they get, without the chat or the meeting.
 */
function RecordingShare({ id }: { id: string }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const [people, setPeople] = useState<Person[]>([]);
  const [result, setResult] = useState<{ ok: boolean; count: number; error?: string } | null>(null);
  const send = () => {
    void request<number>("POST", `/api/v1/recordings/${id}/shares`, { userIds: people.map((p) => p.userId) })
      .then((count) => { setResult({ ok: true, count }); setPeople([]); setOpen(false); })
      .catch((e: unknown) => setResult({ ok: false, count: 0, error: e instanceof ApiError && e.title ? e.title : t("recording.shareFailed") }));
  };
  return <div className="bc-recording-share">
    <button type="button" aria-expanded={open} onClick={() => { setOpen((v) => !v); setResult(null); }}>{t("recording.share")}</button>
    {open && <div role="group" aria-label={t("recording.share")}>
      <PeoplePicker search={searchPeople} chosen={people} onChange={setPeople} />
      <button type="button" className="bc-primary" disabled={people.length === 0} onClick={send}>{t("recording.shareSend")}</button>
      <SharedWith queryKey={["recording-shares", id]} load={() => request<SharedPerson[]>("GET", `/api/v1/recordings/${id}/shares`)}
        remove={(userId) => request<SharedPerson[]>("DELETE", `/api/v1/recordings/${id}/shares${userId ? `/${userId}` : ""}`)} />
    </div>}
    {result && <p role={result.ok ? "status" : "alert"}>{result.ok ? t("recording.shared", { count: result.count }) : result.error}</p>}
  </div>;
}

/**
 * Delete a recording, or restore it from the recycle bin (T-884; Microsoft Support "Delete a meeting recording in Microsoft Teams", read
 * 2026-12-21: "Select Delete and confirm."; "If you delete a meeting recording, you can restore it").
 */
function RecordingBinButton({ id, restore, queryKey }: { id: string; restore: boolean; queryKey: unknown[] }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [error, setError] = useState<string | null>(null);
  const run = () => {
    if (!restore && !window.confirm(t("recording.deleteConfirm", { days: TRASH_DAYS }))) return;
    setError(null);
    void (restore ? request<Recording>("POST", `/api/v1/recordings/${id}/restore`) : request<Recording>("DELETE", `/api/v1/recordings/${id}`))
      .then((saved) => queryClient.setQueryData(queryKey, saved))
      .catch((e: unknown) => setError(e instanceof ApiError && e.title ? e.title : t("recording.binFailed")));
  };
  return <>
    <button type="button" onClick={run}>{t(restore ? "recording.restore" : "recording.delete")}</button>
    {error && <p role="alert">{error}</p>}
  </>;
}
