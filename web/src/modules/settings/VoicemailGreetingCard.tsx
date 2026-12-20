import { Button, Card, Space } from "antd";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { voicemailApi } from "../../api/voicemail";

/** The longest greeting, in seconds (BlueChat's limit). */
export const GREETING_SECONDS = 60;

/**
 * My voicemail greeting (T-761; Microsoft Support "Check your voicemail in Microsoft Teams", read 2026-12-20: "Customize voicemail settings
 * (such as recording a greeting …)"): record (at most a minute), listen, record again, save or delete. Callers hear it before they record.
 */
export function VoicemailGreetingCard() {
  const { t } = useTranslation();
  const [saved, setSaved] = useState<string | null>(null);
  const [take, setTake] = useState<{ blob: Blob; url: string } | null>(null);
  const [left, setLeft] = useState<number | null>(null);
  const [error, setError] = useState<string | null>(null);
  const recorder = useRef<MediaRecorder | null>(null);
  const timer = useRef<number | null>(null);

  useEffect(() => {
    let live = true;
    void voicemailApi.greetingUrl().then((url) => { if (live) setSaved(url); }).catch(() => undefined);
    return () => { live = false; };
  }, []);
  useEffect(() => () => { if (timer.current) window.clearInterval(timer.current); recorder.current?.stream.getTracks().forEach((track) => track.stop()); }, []);

  const stop = () => {
    if (timer.current) { window.clearInterval(timer.current); timer.current = null; }
    if (recorder.current?.state === "recording") recorder.current.stop();
    setLeft(null);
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
        const blob = new Blob(chunks, { type: media.mimeType || "audio/webm" });
        setTake((current) => { if (current) URL.revokeObjectURL(current.url); return { blob, url: URL.createObjectURL(blob) }; });
      };
      recorder.current = media;
      media.start();
      const started = Date.now();
      setLeft(GREETING_SECONDS);
      timer.current = window.setInterval(() => {
        const remaining = GREETING_SECONDS - Math.floor((Date.now() - started) / 1000);
        if (remaining <= 0) stop(); else setLeft(remaining);
      }, 250);
    } catch {
      setError(t("voicemail.noMic"));
    }
  };
  const save = async () => {
    if (!take) return;
    setError(null);
    try {
      await voicemailApi.saveGreeting(take.blob);
      URL.revokeObjectURL(take.url);
      setTake(null);
      setSaved(await voicemailApi.greetingUrl());
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : t("error.generic"));
    }
  };
  const remove = async () => {
    await voicemailApi.removeGreeting().catch(() => undefined);
    setSaved(null);
  };

  return <Card title={<h2 className="bc-card-title">{t("voicemail.greetingTitle")}</h2>}>
    <p>{t("voicemail.greetingHelp")}</p>
    <Space wrap>
      {left !== null
        ? <Button onClick={stop} danger aria-label={t("voicemail.stop")}>{t("voicemail.greetingStop", { seconds: left })}</Button>
        : <Button onClick={() => void record()}>{t(saved || take ? "voicemail.recordAgain" : "voicemail.greetingRecord")}</Button>}
      {take && left === null && <>
        <audio src={take.url} controls aria-label={t("voicemail.greetingPreview")} />
        <Button type="primary" onClick={() => void save()}>{t("voicemail.greetingSave")}</Button>
      </>}
      {saved && !take && left === null && <>
        <audio src={saved} controls aria-label={t("voicemail.greetingSaved")} />
        <Button onClick={() => void remove()}>{t("voicemail.greetingDelete")}</Button>
      </>}
    </Space>
    {error && <p role="alert">{error}</p>}
  </Card>;
}
