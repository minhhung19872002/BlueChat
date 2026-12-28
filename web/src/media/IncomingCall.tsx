import { inDesktopApp, onHost, ringEndHost, ringHost } from "../desktop/bridge";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { useSession } from "../store/session";
import { useSpeaks } from "../layout/voice";
import { startRing, startWaitingBeep, type RingtoneName } from "./ringtone";

const QUICK_REPLIES = ["call.replyLater", "call.replyBusy", "call.replyText"] as const;

/** An incoming call (T-132): who calls, answer with or without video, decline, or decline with a message. Rings while shown. */
export function IncomingCall({ callerName, video, screenShare = false, scamSuspected = false, onBehalfOf = null, quiet = false, waiting = false, topic = null, groupCall = false, place = null, callId = null, onAccept, onDecline, onReply }: {
  callerName: string; video: boolean; onAccept: (video: boolean) => void; onDecline: () => void; onReply: (text: string) => void;
  /** Shared from the chat (T-481): an invitation to watch their screen, joined without my camera. */
  screenShare?: boolean;
  /** Someone of another organisation whose chat request looked like impersonation (T-330): "scam suspected". */
  scamSuspected?: boolean;
  /** Rung for someone else's call (T-528): forwarded to me, or my call group. */
  onBehalfOf?: string | null;
  /** A call group I set to "Banner" (T-767): shown without ringing. */
  quiet?: boolean;
  /** A second call while I am in one (T-774): the call waiting beep instead of the ringtone; answering ends the call I am in. */
  waiting?: boolean;
  /** "A short call topic appears on the incoming call screen, before you answer" (T-784): a call transferred to me with context. */
  topic?: string | null;
  /** Rung in a chat of several people, and that chat's name when it has one (T-942). */
  groupCall?: boolean;
  place?: string | null;
  /** Shown by the desktop app too while its window is not in front (T-945). */
  callId?: string | null;
}) {
  const { t } = useTranslation();
  const [replying, setReplying] = useState(false);
  const [text, setText] = useState("");
  // Forwarded calls (rung for someone else) have their own ringtone (T-771).
  const ringtone = useSession((state) => (onBehalfOf ? state.settings.forwardedRingtone : state.settings.ringtone) ?? "classic") as RingtoneName;
  const large = useSession((state) => state.settings.incomingCallWindow === "large");
  const accept = inDesktopApp() ? "Ctrl+Shift" : "Alt+Shift";
  // "Play sound with incoming calls" (T-571): off, the call shows without ringing.
  const callSounds = useSession((state) => state.settings.callSounds ?? true);
  const waitingBeep = useSession((state) => state.settings.callWaitingBeep !== false);
  // Shown in every window, heard from one (BUG-236).
  const speaks = useSpeaks();
  useEffect(() => !callSounds || quiet || !speaks ? undefined : waiting ? (waitingBeep ? startWaitingBeep() : undefined) : startRing(ringtone),
    [ringtone, callSounds, quiet, speaks, waiting, waitingBeep]);
  // Microsoft Support "Keyboard shortcuts for Microsoft Teams" (read 2026-12-14): "Accept video call." Ctrl+Shift+A, "Accept audio
  // call." Ctrl+Shift+S, "Decline call." Ctrl+Shift+D (T-389); the web app accepts with Alt+Shift+A and Alt+Shift+S (T-433), which a
  // browser does not keep for itself. Both work everywhere; the buttons name the one for where BlueChat runs.
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (!event.shiftKey || event.metaKey || event.ctrlKey === event.altKey) return;
      if (event.altKey && event.code === "KeyD") return;
      if (event.code === "KeyA" && video) onAccept(true);
      else if (event.code === "KeyS") onAccept(false);
      else if (event.code === "KeyD") onDecline();
      else return;
      event.preventDefault();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [video, onAccept, onDecline]);
  const title = t(screenShare ? "call.incomingScreen" : video ? "call.incomingVideo" : "call.incomingAudio", { name: callerName });
  const about = [scamSuspected && t("call.scamSuspected"), groupCall && (place ? t("call.inGroup", { place }) : t("call.groupCall")), onBehalfOf && t("call.onBehalfOf", { name: onBehalfOf }),
    waiting && t("call.waitingEndsCurrent"), topic && t("call.contextTopicIs", { topic })].filter(Boolean).join(" · ");
  const buttons = [t("call.decline"), t(screenShare ? "call.acceptScreen" : "call.acceptAudio"), ...(video ? [t("call.acceptVideo")] : [])].join("\n");
  const replies = ["call.reply", ...QUICK_REPLIES].map((key) => t(key)).join("\n");
  useEffect(() => { if (callId) ringHost(callId, title, about, buttons.split("\n"), replies.split("\n")); }, [callId, title, about, buttons, replies]);
  useEffect(() => callId ? ringEndHost : undefined, [callId]);
  const answered = useRef<(answer: "decline" | "audio" | "video") => void>(() => undefined);
  answered.current = (answer) => { if (answer === "decline") onDecline(); else onAccept(answer === "video"); };
  const said = useRef(onReply);
  said.current = onReply;
  useEffect(() => onHost((message) => {
    if (message.type === "ringAnswer" && message.call === callId) answered.current(message.answer);
    else if (message.type === "ringReply" && message.call === callId) said.current(message.body);
  }), [callId]);
  return (
    <div className={large ? "bc-call-incoming bc-call-incoming-large" : "bc-call-incoming"} role="alertdialog" aria-labelledby="bc-call-incoming-title">
      <p id="bc-call-incoming-title">{title}</p>
      {groupCall && <p className="bc-call-for">{place ? t("call.inGroup", { place }) : t("call.groupCall")}</p>}
      {onBehalfOf && <p className="bc-call-for">{t("call.onBehalfOf", { name: onBehalfOf })}</p>}
      {waiting && <p className="bc-call-for">{t("call.waitingEndsCurrent")}</p>}
      {topic && <p className="bc-call-topic">{t("call.contextTopicIs", { topic })}</p>}
      {scamSuspected && <p className="bc-call-scam"><strong>{t("call.scamSuspected")}</strong> {t("call.scamHint", { name: callerName })}</p>}
      <div className="bc-call-incoming-actions">
        {video && <button type="button" className="bc-call-accept" title={`${accept}+A`} onClick={() => onAccept(true)}>{t("call.acceptVideo")}</button>}
        <button type="button" className="bc-call-accept" title={`${accept}+S`} onClick={() => onAccept(false)}>{t(screenShare ? "call.acceptScreen" : "call.acceptAudio")}</button>
        <button type="button" className="bc-call-decline" title="Ctrl+Shift+D" onClick={onDecline}>{t("call.decline")}</button>
        <button type="button" className="bc-call-reply" aria-expanded={replying} onClick={() => setReplying((open) => !open)}>{t("call.reply")}</button>
      </div>
      {replying && (
        <div className="bc-call-replies">
          {QUICK_REPLIES.map((key) => <button key={key} type="button" onClick={() => onReply(t(key))}>{t(key)}</button>)}
          <form onSubmit={(event) => { event.preventDefault(); if (text.trim()) onReply(text.trim()); }}>
            <input aria-label={t("call.replyOwn")} placeholder={t("call.replyOwn")} value={text} maxLength={500} onChange={(event) => setText(event.target.value)} />
            <button type="submit" disabled={!text.trim()}>{t("call.replySend")}</button>
          </form>
        </div>
      )}
    </div>
  );
}
