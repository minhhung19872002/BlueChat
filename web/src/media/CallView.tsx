import { AudioMutedOutlined, AudioOutlined, DesktopOutlined, MessageOutlined, PauseCircleOutlined, PhoneOutlined, UserAddOutlined, VideoCameraOutlined } from "@ant-design/icons";
import { CallChat } from "./CallChat";
import { startHoldTone } from "./ringtone";
import { useEffect, useRef, useState } from "react";
import { callsApi } from "../api/calls";
import { useTranslation } from "react-i18next";
import type { CallConnection, CallSnapshot } from "./callConnection";

function TrackVideo({ track, muted = false, label }: { track: MediaStreamTrack | MediaStream; muted?: boolean; label: string }) {
  const ref = useRef<HTMLVideoElement>(null);
  useEffect(() => {
    if (ref.current) ref.current.srcObject = track instanceof MediaStream ? track : new MediaStream([track]);
  }, [track]);
  return <video ref={ref} autoPlay playsInline muted={muted} aria-label={label} />;
}

/** Plays BlueChat's hold tone while everyone else has put me on hold (T-137). */
function HoldTone() {
  useEffect(() => startHoldTone(), []);
  return null;
}

function TrackAudio({ track }: { track: MediaStreamTrack }) {
  const ref = useRef<HTMLAudioElement>(null);
  useEffect(() => {
    if (ref.current) ref.current.srcObject = new MediaStream([track]);
  }, [track]);
  return <audio ref={ref} autoPlay />;
}

/** Adds people to the call (T-134): search the organisation, pick someone; they ring. */
function AddPeople({ callId, inCall, onClose }: { callId: string; inCall: string[]; onClose: () => void }) {
  const { t } = useTranslation();
  const [query, setQuery] = useState("");
  const [found, setFound] = useState<{ userId: string; displayName: string }[]>([]);
  const [added, setAdded] = useState<string[]>([]);
  useEffect(() => {
    if (query.trim().length < 2) { setFound([]); return; }
    let live = true;
    const timer = window.setTimeout(() => void callsApi.people(query.trim()).then((people) => { if (live) setFound(people); }).catch(() => undefined), 250);
    return () => { live = false; window.clearTimeout(timer); };
  }, [query]);
  return (
    <div className="bc-call-add" role="dialog" aria-label={t("call.addPeople")}>
      <input autoFocus aria-label={t("call.searchPeople")} placeholder={t("call.searchPeople")} value={query} onChange={(event) => setQuery(event.target.value)} />
      <ul>
        {found.filter((p) => !inCall.includes(p.userId)).map((p) => (
          <li key={p.userId}>
            <span>{p.displayName}</span>
            <button type="button" disabled={added.includes(p.userId)} onClick={() => void callsApi.invite(callId, p.userId).then(() => setAdded((a) => [...a, p.userId]))}>
              {added.includes(p.userId) ? t("call.ringing") : t("call.add")}
            </button>
          </li>
        ))}
      </ul>
      <button type="button" onClick={onClose}>{t("call.dismiss")}</button>
    </div>
  );
}

/** The call over the app (T-130, T-131): one tile per other participant, my own picture small, controls at the bottom. */
export function CallView({ snapshot, connection, callId, conversationId, onHangUp }: {
  snapshot: CallSnapshot; connection: CallConnection; callId: string; conversationId?: string; onHangUp: () => void;
}) {
  const { t } = useTranslation();
  const [adding, setAdding] = useState(false);
  const [chatting, setChatting] = useState(false);
  const local = connection.localStream;
  return (
    <section className="bc-call" aria-label={t("call.title")}>
      <p className="bc-call-status" role="status">
        {snapshot.state === "connecting" ? t("call.connecting") : snapshot.state === "reconnecting" ? t("call.reconnecting")
          : snapshot.onHold ? t("call.youHold")
          : snapshot.participants.length > 0 && snapshot.participants.every((p) => snapshot.held.includes(p.id)) ? t("call.theyHold")
          : snapshot.participants.length === 0 ? t("call.waiting") : t("call.inCall", { count: snapshot.participants.length + 1 })}
      </p>
      {snapshot.sharing.slice(0, 1).map((id) => {
        const track = snapshot.video.get(`screen:${id}`);
        const name = snapshot.participants.find((p) => p.id === id)?.name ?? "";
        return track && <figure key={`screen-${id}`} className="bc-call-tile bc-call-screen">
          <TrackVideo track={track} label={t("call.screenOf", { name })} muted /><figcaption>{t("call.screenOf", { name })}</figcaption>
        </figure>;
      })}
      <div className="bc-call-grid" data-count={Math.max(1, snapshot.participants.length)}>
        {snapshot.participants.map((p) => {
          const track = snapshot.video.get(p.id);
          return (
            <figure key={p.id} className={`bc-call-tile${snapshot.speaker === p.id ? " bc-call-speaking" : ""}`}>
              {track ? <TrackVideo track={track} label={p.name} muted /> : <span className="bc-call-initials" aria-hidden="true">{p.name.slice(0, 1).toUpperCase()}</span>}
              <figcaption>{p.name}</figcaption>
            </figure>
          );
        })}
      </div>
      {local && snapshot.cameraOn && <div className="bc-call-self"><TrackVideo track={local} muted label={t("call.you")} /></div>}
      {!snapshot.onHold && snapshot.audio.map((track) => <TrackAudio key={track.id} track={track} />)}
      {!snapshot.onHold && snapshot.participants.length > 0 && snapshot.participants.every((p) => snapshot.held.includes(p.id)) && <HoldTone />}
      <div className="bc-call-controls">
        <button type="button" aria-pressed={!snapshot.micOn} aria-label={snapshot.micOn ? t("call.mute") : t("call.unmute")} onClick={() => connection.setMic(!snapshot.micOn)}>
          {snapshot.micOn ? <AudioOutlined aria-hidden="true" /> : <AudioMutedOutlined aria-hidden="true" />}
        </button>
        <button type="button" aria-pressed={!snapshot.cameraOn} aria-label={snapshot.cameraOn ? t("call.cameraOff") : t("call.cameraOn")}
          onClick={() => void connection.setCamera(!snapshot.cameraOn).catch(() => undefined)}>
          <VideoCameraOutlined aria-hidden="true" />
        </button>
        {"getDisplayMedia" in (navigator.mediaDevices ?? {}) && <button type="button" aria-pressed={snapshot.sharingScreen}
          aria-label={snapshot.sharingScreen ? t("call.stopSharing") : t("call.shareScreen")}
          onClick={() => void (snapshot.sharingScreen ? connection.stopSharing() : connection.shareScreen()).catch(() => undefined)}>
          <DesktopOutlined aria-hidden="true" />
        </button>}
        <button type="button" aria-pressed={snapshot.onHold} aria-label={snapshot.onHold ? t("call.resume") : t("call.hold")}
          onClick={() => connection.setHold(!snapshot.onHold)}><PauseCircleOutlined aria-hidden="true" /></button>
        {conversationId && <button type="button" aria-pressed={chatting} aria-label={t("call.chat")} onClick={() => setChatting((open) => !open)}>
          <MessageOutlined aria-hidden="true" />
        </button>}
        <button type="button" aria-pressed={adding} aria-label={t("call.addPeople")} onClick={() => setAdding((open) => !open)}><UserAddOutlined aria-hidden="true" /></button>
        <button type="button" className="bc-call-hangup" aria-label={t("call.hangUp")} onClick={onHangUp}><PhoneOutlined aria-hidden="true" /></button>
      </div>
      {chatting && conversationId && <CallChat conversationId={conversationId} onClose={() => setChatting(false)} />}
      {adding && <AddPeople callId={callId} inCall={snapshot.participants.map((p) => p.id)} onClose={() => setAdding(false)} />}
      {snapshot.error && <p className="bc-call-error-inline" role="alert">{snapshot.error}</p>}
    </section>
  );
}
