import { Button, Card, Space } from "antd";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { namePronunciationApi } from "../../api/namePronunciation";
import { useSession } from "../../store/session";

/** "The maximum length is 10 seconds." */
export const MAX_SECONDS = 10;

/**
 * Name pronunciation (T-751; Microsoft Support "Record and display your name pronunciation on your profile card", read 2026-12-20): select the
 * microphone to record, select it again to stop (at most 10 seconds); "save, preview, or retake"; the speaker plays it; the trash deletes it
 * after "Yes, delete". Colleagues play it from the speaker next to the name on the profile card.
 */
export function NamePronunciationCard() {
  const { t } = useTranslation();
  const me = useSession((state) => state.me);
  const [saved, setSaved] = useState<string | null>(null);
  const [take, setTake] = useState<{ blob: Blob; url: string } | null>(null);
  const [left, setLeft] = useState<number | null>(null);
  const [confirming, setConfirming] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const recorder = useRef<MediaRecorder | null>(null);
  const timer = useRef<number | null>(null);
  const on = me?.namePronunciation !== false;
  const userId = me?.userId;

  useEffect(() => {
    if (!on || !userId) return;
    let live = true;
    void namePronunciationApi.url(userId).then((url) => { if (live) setSaved(url); }).catch(() => undefined);
    return () => { live = false; };
  }, [on, userId]);
  useEffect(() => () => { if (timer.current) window.clearInterval(timer.current); recorder.current?.stream.getTracks().forEach((track) => track.stop()); }, []);
  if (!on) return null;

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
      setLeft(MAX_SECONDS);
      timer.current = window.setInterval(() => {
        const remaining = MAX_SECONDS - Math.floor((Date.now() - started) / 1000);
        if (remaining <= 0) stop(); else setLeft(remaining);
      }, 250);
    } catch {
      setError(t("settings.pronunciation.noMic"));
    }
  };
  const save = async () => {
    if (!take || !userId) return;
    setError(null);
    try {
      await namePronunciationApi.save(take.blob);
      URL.revokeObjectURL(take.url);
      setTake(null);
      setSaved(await namePronunciationApi.url(userId));
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : t("error.generic"));
    }
  };
  const remove = async () => {
    setConfirming(false);
    await namePronunciationApi.remove().catch(() => undefined);
    setSaved(null);
  };

  return <Card title={<h2 className="bc-card-title">{t("settings.pronunciation.title")}</h2>}>
    <p>{t("settings.pronunciation.help")}</p>
    <Space wrap>
      {left !== null
        ? <Button onClick={stop} danger aria-label={t("settings.pronunciation.stop")}>{t("settings.pronunciation.stopLeft", { seconds: left })}</Button>
        : <Button onClick={() => void record()}>{t(saved || take ? "settings.pronunciation.recordAgain" : "settings.pronunciation.record")}</Button>}
      {take && left === null && <>
        <audio src={take.url} controls aria-label={t("settings.pronunciation.preview")} />
        <Button type="primary" onClick={() => void save()}>{t("settings.pronunciation.save")}</Button>
      </>}
      {saved && !take && left === null && <>
        <audio src={saved} controls aria-label={t("settings.pronunciation.saved")} />
        {confirming
          ? <><span role="alert">{t("settings.pronunciation.deleteConfirm")}</span>
            <Button danger onClick={() => void remove()}>{t("settings.pronunciation.yesDelete")}</Button>
            <Button onClick={() => setConfirming(false)}>{t("composer.cancel")}</Button></>
          : <Button onClick={() => setConfirming(true)}>{t("settings.pronunciation.delete")}</Button>}
      </>}
    </Space>
    {error && <p role="alert">{error}</p>}
  </Card>;
}
