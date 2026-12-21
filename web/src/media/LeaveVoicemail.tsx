import { Button, Modal, Space } from "antd";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { voicemailApi, type VoicemailTarget } from "../api/voicemail";

/**
 * Leaving a voicemail (T-760) after a one-on-one call I placed went unanswered: record (at most the server's limit), listen, record again
 * or send; closing it leaves nothing.
 */
export function LeaveVoicemail({ callId, target, onClose, onTransfer }: {
  callId: string; target: VoicemailTarget; onClose: () => void;
  /** Call the person their answer rule transfers to (T-849). */
  onTransfer?: (userId: string) => void;
}) {
  const { t } = useTranslation();
  // Call answer rules (T-849): "Transfer the call to someone else" calls that person straight away.
  const rule = target.answerRule ?? "record";
  const transferTo = target.transferToId && onTransfer ? { id: target.transferToId, name: target.transferToName ?? "" } : null;
  useEffect(() => {
    if (rule === "transfer" && transferTo) { onTransfer?.(transferTo.id); onClose(); }
  }, []); // eslint-disable-line react-hooks/exhaustive-deps
  const [take, setTake] = useState<{ blob: Blob; url: string; seconds: number } | null>(null);
  const [elapsed, setElapsed] = useState<number | null>(null);
  const [sending, setSending] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const recorder = useRef<MediaRecorder | null>(null);
  const timer = useRef<number | null>(null);
  const started = useRef(0);
  // Their greeting first (T-761), when they recorded one.
  const [greeting, setGreeting] = useState<string | null>(null);
  useEffect(() => {
    if (!target.greeting) return;
    let live = true;
    let url: string | null = null;
    void voicemailApi.calleeGreetingUrl(callId).then((u) => { url = u; if (live) setGreeting(u); else URL.revokeObjectURL(u); }).catch(() => undefined);
    return () => { live = false; if (url) URL.revokeObjectURL(url); };
  }, [callId, target.greeting]);

  // A typed greeting (T-772), else, when they recorded none either, the default greeting in the language they chose for it (T-848; Microsoft
  // Support "Manage your call settings in Microsoft Teams": "Choose a language for your default greeting"). Shown, and read aloud by this
  // device's own speech where it has one.
  const language = target.greetingLanguage ?? undefined;
  const spoken = target.greetingText
    || (target.greeting || rule === "transfer" ? null : t("voicemail.defaultGreeting", { name: target.recipientName, lng: language }));
  useEffect(() => {
    if (!spoken || typeof window.speechSynthesis === "undefined") return;
    const utterance = new SpeechSynthesisUtterance(spoken);
    if (language) utterance.lang = language;
    window.speechSynthesis.speak(utterance);
    return () => window.speechSynthesis.cancel();
  }, [spoken, language]);

  useEffect(() => () => {
    if (timer.current) window.clearInterval(timer.current);
    recorder.current?.stream.getTracks().forEach((track) => track.stop());
  }, []);
  useEffect(() => () => { if (take) URL.revokeObjectURL(take.url); }, [take]);

  const stop = () => {
    if (timer.current) { window.clearInterval(timer.current); timer.current = null; }
    if (recorder.current?.state === "recording") recorder.current.stop();
    setElapsed(null);
  };
  const record = async () => {
    setError(null);
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ audio: true });
      const media = new MediaRecorder(stream);
      const chunks: Blob[] = [];
      media.ondataavailable = (event) => { if (event.data.size > 0) chunks.push(event.data); };
      media.onstop = () => {
        stream.getTracks().forEach((track) => track.stop());
        const seconds = Math.min(target.maxSeconds, Math.max(1, Math.round((Date.now() - started.current) / 1000)));
        const blob = new Blob(chunks, { type: media.mimeType || "audio/webm" });
        setTake({ blob, url: URL.createObjectURL(blob), seconds });
      };
      recorder.current = media;
      setTake(null);
      media.start();
      started.current = Date.now();
      setElapsed(0);
      timer.current = window.setInterval(() => {
        const seconds = Math.floor((Date.now() - started.current) / 1000);
        if (seconds >= target.maxSeconds) stop(); else setElapsed(seconds);
      }, 250);
    } catch {
      setError(t("voicemail.noMic"));
    }
  };
  const send = async () => {
    if (!take) return;
    setSending(true);
    setError(null);
    try {
      await voicemailApi.leave(callId, take.blob, take.seconds);
      onClose();
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : t("error.generic"));
      setSending(false);
    }
  };
  const clock = (seconds: number) => `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, "0")}`;

  return <Modal open title={t("voicemail.leaveTitle", { name: target.recipientName })} onCancel={() => { stop(); onClose(); }} footer={null} destroyOnHidden>
    {rule === "transfer" && transferTo ? <p role="status">{t("voicemail.transferring", { name: transferTo.name })}</p>
      : <p>{rule === "greetingThenEnd" ? t("voicemail.endsHere")
        : t("voicemail.leaveText", { name: target.recipientName, minutes: Math.round(target.maxSeconds / 60) })}</p>}
    {spoken && <blockquote className="bc-voicemail-greeting-text" lang={language} aria-label={t("voicemail.theirGreeting", { name: target.recipientName })}>
      {spoken}</blockquote>}
    {greeting && <audio className="bc-voicemail-greeting" src={greeting} controls autoPlay aria-label={t("voicemail.theirGreeting", { name: target.recipientName })} />}
    <Space wrap>
      {rule === "recordOrTransfer" && transferTo && elapsed === null && !take
        && <Button onClick={() => { onTransfer?.(transferTo.id); onClose(); }}>{t("voicemail.transferToName", { name: transferTo.name })}</Button>}
      {(rule === "record" || rule === "recordOrTransfer") && (elapsed !== null
        ? <Button danger onClick={stop} aria-label={t("voicemail.stop")}>{t("voicemail.stopAt", { time: clock(elapsed), limit: clock(target.maxSeconds) })}</Button>
        : <Button onClick={() => void record()}>{t(take ? "voicemail.recordAgain" : "voicemail.record")}</Button>)}
      {take && elapsed === null && <>
        <audio src={take.url} controls aria-label={t("voicemail.preview")} />
        <Button type="primary" loading={sending} onClick={() => void send()}>{t("voicemail.send")}</Button>
      </>}
      <Button onClick={() => { stop(); onClose(); }}>{t("voicemail.noThanks")}</Button>
    </Space>
    {error && <p role="alert">{error}</p>}
  </Modal>;
}
