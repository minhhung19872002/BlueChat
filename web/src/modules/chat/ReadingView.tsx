import { ReadOutlined } from "@ant-design/icons";
import { Modal } from "antd";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";

const SIZES = [1.25, 1.5, 1.875, 2.25, 2.75] as const;

/** The browser's speech, when it has one; injectable for tests. */
export interface Speech { speak: (text: string, lang: string, onEnd: () => void) => void; cancel: () => void }

export const browserSpeech: Speech | null = typeof window !== "undefined" && "speechSynthesis" in window ? {
  speak: (text, lang, onEnd) => {
    const utterance = new SpeechSynthesisUtterance(text);
    utterance.lang = lang;
    utterance.onend = onEnd;
    utterance.onerror = onEnd;
    window.speechSynthesis.speak(utterance);
  },
  cancel: () => window.speechSynthesis.cancel(),
} : null;

/**
 * A reading view of one message (T-355): its text alone, large and roomy, in a text size the reader picks (kept on this device), with
 * the browser reading it aloud where it can. Same purpose as Teams' full-screen reader; BlueChat's own layout and name.
 */
export function ReadingView({ author, text, speech = browserSpeech }: { author: string; text: string; speech?: Speech | null }) {
  const { t, i18n } = useTranslation();
  const [open, setOpen] = useState(false);
  const [size, setSize] = useState(() => {
    const kept = Number(localStorage.getItem("bc.reading.size"));
    return SIZES.findIndex((value) => value === kept) >= 0 ? kept : SIZES[1];
  });
  const [speaking, setSpeaking] = useState(false);
  // Speech stops when the view closes or goes away.
  useEffect(() => {
    if (!open && speaking) { speech?.cancel(); setSpeaking(false); }
  }, [open, speaking, speech]);
  useEffect(() => () => speech?.cancel(), [speech]);
  const choose = (value: number) => { setSize(value); localStorage.setItem("bc.reading.size", String(value)); };
  const index = SIZES.findIndex((value) => value === size);
  return <>
    <button type="button" className="bc-chat-action" aria-label={t("reading.open")} onClick={() => setOpen(true)}><ReadOutlined aria-hidden="true" /></button>
    <Modal open={open} title={t("reading.title", { name: author })} onCancel={() => setOpen(false)} footer={null} width="min(56rem, 94vw)" destroyOnHidden>
      <div className="bc-reading-tools" role="group" aria-label={t("reading.tools")}>
        <button type="button" disabled={index <= 0} onClick={() => choose(SIZES[index - 1]!)}>{t("reading.smaller")}</button>
        <button type="button" disabled={index >= SIZES.length - 1} onClick={() => choose(SIZES[index + 1]!)}>{t("reading.larger")}</button>
        {speech && <button type="button" aria-pressed={speaking} onClick={() => {
          if (speaking) { speech.cancel(); setSpeaking(false); return; }
          setSpeaking(true);
          speech.speak(text, i18n.language, () => setSpeaking(false));
        }}>{t(speaking ? "reading.stop" : "reading.readAloud")}</button>}
      </div>
      <div className="bc-reading-text" style={{ fontSize: `${size}rem` }}>{text}</div>
    </Modal>
  </>;
}
