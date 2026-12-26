import { ReadOutlined } from "@ant-design/icons";
import { Modal } from "antd";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { useSession } from "../../store/session";
import { named } from "../../layout/iconTips";

const SIZES = [1.25, 1.5, 1.875, 2.25, 2.75] as const;
const RATES = [0.75, 1, 1.25, 1.5] as const;
const PAGES = ["plain", "paper", "night"] as const;
type Page = (typeof PAGES)[number];

/** What the browser says it is reading: where the word starts in the text and how long it is. */
export interface SpokenWord { start: number; length: number }

/** The browser's speech, when it has one; injectable for tests. */
export interface Speech {
  speak: (text: string, lang: string, onEnd: () => void, options?: { rate?: number; onWord?: (word: SpokenWord) => void }) => void;
  cancel: () => void;
}

export const browserSpeech: Speech | null = typeof window !== "undefined" && "speechSynthesis" in window ? {
  speak: (text, lang, onEnd, options) => {
    const utterance = new SpeechSynthesisUtterance(text);
    utterance.lang = lang;
    utterance.rate = options?.rate ?? 1;
    utterance.onend = onEnd;
    utterance.onerror = onEnd;
    utterance.onboundary = (event) => {
      if (event.name !== "word" || !options?.onWord) return;
      // Some voices leave charLength out: the word then runs to the next space.
      const length = event.charLength || (text.slice(event.charIndex).search(/\s/) + 1 || text.length - event.charIndex + 1) - 1;
      options.onWord({ start: event.charIndex, length });
    };
    window.speechSynthesis.speak(utterance);
  },
  cancel: () => window.speechSynthesis.cancel(),
} : null;

/** The reader's choices, kept on this device (T-355 size, T-474 the rest). */
interface Choices { size: number; rate: number; wide: boolean; page: Page }

function loadChoices(): Choices {
  let kept: Partial<Choices> = {};
  try { kept = JSON.parse(localStorage.getItem("bc.reading") ?? "{}") as Partial<Choices>; } catch { kept = {}; }
  const oldSize = Number(localStorage.getItem("bc.reading.size"));
  const size = kept.size ?? oldSize;
  return {
    size: SIZES.some((value) => value === size) ? size : SIZES[1],
    rate: RATES.some((value) => value === kept.rate) ? kept.rate! : 1,
    wide: kept.wide === true,
    page: PAGES.includes(kept.page as Page) ? kept.page as Page : "plain",
  };
}

/**
 * A reading view of one message (T-355, T-474): its text alone, large and roomy, in a text size, line spacing, page colour and reading
 * speed the reader picks (kept on this device), with the browser reading it aloud where it can and the word being read marked. Same
 * purpose as Teams' full-screen reader on a message; BlueChat's own layout and name.
 */
export function ReadingView({ author, text, speech = browserSpeech }: { author: string; text: string; speech?: Speech | null }) {
  const { t, i18n } = useTranslation();
  const [open, setOpen] = useState(false);
  const [choices, setChoices] = useState(loadChoices);
  const [speaking, setSpeaking] = useState(false);
  const [word, setWord] = useState<SpokenWord | null>(null);
  // The messaging policy can turn the reading view off (T-475).
  const allowed = useSession((state) => state.me?.readingView) !== false;
  // Speech stops when the view closes or goes away.
  useEffect(() => {
    if (!open && speaking) { speech?.cancel(); setSpeaking(false); setWord(null); }
  }, [open, speaking, speech]);
  useEffect(() => () => speech?.cancel(), [speech]);
  const choose = (change: Partial<Choices>) => {
    const next = { ...choices, ...change };
    setChoices(next);
    localStorage.setItem("bc.reading", JSON.stringify(next));
  };
  const stop = () => { speech?.cancel(); setSpeaking(false); setWord(null); };
  const read = (rate: number) => {
    if (!speech) return;
    speech.cancel();
    setSpeaking(true);
    setWord(null);
    speech.speak(text, i18n.language, () => { setSpeaking(false); setWord(null); }, { rate, onWord: setWord });
  };
  const index = SIZES.findIndex((value) => value === choices.size);
  const marked = word && word.length > 0 && word.start + word.length <= text.length
    ? <>{text.slice(0, word.start)}<mark className="bc-reading-word">{text.slice(word.start, word.start + word.length)}</mark>{text.slice(word.start + word.length)}</>
    : text;
  if (!allowed) return null;
  return <>
    <button type="button" className="bc-chat-action" {...named(t("reading.open"))} onClick={() => setOpen(true)}><ReadOutlined aria-hidden="true" /></button>
    <Modal open={open} title={t("reading.title", { name: author })} onCancel={() => setOpen(false)} footer={null} width="min(56rem, 94vw)" destroyOnHidden
      className={`bc-reading is-${choices.page}`}>
      <div className="bc-reading-tools" role="group" aria-label={t("reading.tools")}>
        <button type="button" disabled={index <= 0} onClick={() => choose({ size: SIZES[index - 1]! })}>{t("reading.smaller")}</button>
        <button type="button" disabled={index >= SIZES.length - 1} onClick={() => choose({ size: SIZES[index + 1]! })}>{t("reading.larger")}</button>
        <button type="button" aria-pressed={choices.wide} onClick={() => choose({ wide: !choices.wide })}>{t("reading.wide")}</button>
        <label>{t("reading.page")}
          <select value={choices.page} onChange={(event) => choose({ page: event.target.value as Page })}>
            {PAGES.map((page) => <option key={page} value={page}>{t(`reading.page_${page}`)}</option>)}
          </select>
        </label>
        {speech && <>
          <button type="button" aria-pressed={speaking} onClick={() => speaking ? stop() : read(choices.rate)}>{t(speaking ? "reading.stop" : "reading.readAloud")}</button>
          <label>{t("reading.speed")}
            <select value={choices.rate} onChange={(event) => {
              const rate = Number(event.target.value);
              choose({ rate });
              // A new speed applies at once: the browser cannot change it mid-sentence, so reading starts again.
              if (speaking) read(rate);
            }}>
              {RATES.map((rate) => <option key={rate} value={rate}>{`${rate}×`}</option>)}
            </select>
          </label>
        </>}
      </div>
      <div className={`bc-reading-text${choices.wide ? " is-wide" : ""}`} style={{ fontSize: `${choices.size}rem` }} aria-live="off">{marked}</div>
    </Modal>
  </>;
}
