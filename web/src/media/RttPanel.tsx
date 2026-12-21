import { CloseOutlined, ExportOutlined, SettingOutlined } from "@ant-design/icons";
import { useEffect, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { useTranslation } from "react-i18next";
import { MAX_RTT_TEXT, type CallParticipant, type RttLine } from "./callConnection";

/** How the feed's text looks (T-845; "Caption styles" changes "font style, size, and color"; settings "take effect immediately"). */
export const RTT_STYLE_KEY = "bc.rtt.style";
export const RTT_SIZES = ["small", "medium", "large"] as const;
export const RTT_COLORS = ["default", "yellow", "cyan", "white"] as const;
interface RttStyle { size: (typeof RTT_SIZES)[number]; color: (typeof RTT_COLORS)[number] }
function readStyle(): RttStyle {
  try {
    const kept = JSON.parse(localStorage.getItem(RTT_STYLE_KEY) ?? "{}") as Partial<RttStyle>;
    return { size: RTT_SIZES.includes(kept.size!) ? kept.size! : "medium", color: RTT_COLORS.includes(kept.color!) ? kept.color! : "default" };
  } catch {
    return { size: "medium", color: "default" };
  }
}

/** A window of its own for the feed (T-845), with this page's styles; null when the browser refuses one. */
function openWindow(title: string): { win: Window; root: HTMLElement } | null {
  const win = window.open("", "bc-rtt", "popup,width=420,height=640");
  if (!win) return null;
  win.document.title = title;
  win.document.head.innerHTML = "";
  for (const node of Array.from(document.querySelectorAll("style, link[rel='stylesheet']"))) {
    const copy = node.cloneNode(true) as HTMLElement;
    // The new window is about:blank: stylesheet links go there by their full address.
    if (node instanceof HTMLLinkElement) copy.setAttribute("href", node.href);
    win.document.head.appendChild(copy);
  }
  win.document.body.innerHTML = "";
  win.document.body.className = "bc-rtt-window";
  const root = win.document.createElement("div");
  win.document.body.appendChild(root);
  return { win, root };
}

/** After this long without a keystroke, what I typed becomes a message in the feed. */
export const RTT_IDLE_MS = 1500;

/**
 * Real-time text beside the call (T-639; Microsoft Support "Real-Time Text (RTT) In Microsoft Teams", read 2026-12-15: text "transmitted
 * instantly, character by character as it's typed, without needing to press send"; "When you stop typing, your message will become part
 * of the feed"). Others' text shows as they type it; mine goes out on every keystroke.
 */
export function RttPanel({ feed, drafts, participants, selfId, canType, onType, onClose }: {
  feed: RttLine[]; drafts: Record<string, string>; participants: CallParticipant[]; selfId: string; canType: boolean;
  onType: (text: string, done: boolean) => void; onClose: () => void;
}) {
  const { t } = useTranslation();
  const [text, setText] = useState("");
  const idle = useRef<number | undefined>(undefined);
  const nameOf = (id: string) => id === selfId ? t("call.rttYou") : participants.find((p) => p.id === id)?.name || t("call.rttSomeone");
  const finish = (value: string) => {
    window.clearTimeout(idle.current);
    if (value) onType(value, true);
    setText("");
  };
  useEffect(() => () => window.clearTimeout(idle.current), []);
  const change = (value: string) => {
    const whole = value.slice(0, MAX_RTT_TEXT);
    setText(whole);
    onType(whole, false);
    window.clearTimeout(idle.current);
    idle.current = window.setTimeout(() => finish(whole), RTT_IDLE_MS);
  };
  const typing = Object.entries(drafts).filter(([, draft]) => draft);
  // "Next to the RTT feed, select Open RTT/Captions in new window"; "Close the RTT window to view the feed in the meeting window." (T-845)
  const [popped, setPopped] = useState<{ win: Window; root: HTMLElement } | null>(null);
  useEffect(() => {
    if (!popped) return;
    const back = () => setPopped(null);
    popped.win.addEventListener("pagehide", back);
    const timer = window.setInterval(() => { if (popped.win.closed) back(); }, 500);
    return () => { popped.win.removeEventListener("pagehide", back); window.clearInterval(timer); };
  }, [popped]);
  useEffect(() => () => { if (popped && !popped.win.closed) popped.win.close(); }, [popped]);
  const [style, setStyleState] = useState<RttStyle>(readStyle);
  const [styling, setStyling] = useState(false);
  const setStyle = (next: RttStyle) => { setStyleState(next); localStorage.setItem(RTT_STYLE_KEY, JSON.stringify(next)); };
  const panel = <aside className={`bc-call-chat bc-call-rtt bc-rtt-size-${style.size} bc-rtt-color-${style.color}`} aria-label={t("call.rtt")}>
    <header><h2>{t("call.rtt")}</h2>
      <button type="button" aria-label={t("call.rttStyle")} aria-expanded={styling} onClick={() => setStyling((v) => !v)}><SettingOutlined aria-hidden="true" /></button>
      {popped
        ? <button type="button" aria-label={t("call.rttBack")} onClick={() => { popped.win.close(); setPopped(null); }}><CloseOutlined aria-hidden="true" /></button>
        : <>
          <button type="button" aria-label={t("call.rttPopOut")} onClick={() => setPopped(openWindow(t("call.rtt")))}><ExportOutlined aria-hidden="true" /></button>
          <button type="button" aria-label={t("call.rttClose")} onClick={onClose}><CloseOutlined aria-hidden="true" /></button>
        </>}
    </header>
    {styling && <div className="bc-call-rtt-style" role="group" aria-label={t("call.rttStyle")}>
      <label>{t("call.rttSize")}
        <select value={style.size} onChange={(event) => setStyle({ ...style, size: event.target.value as RttStyle["size"] })}>
          {RTT_SIZES.map((size) => <option key={size} value={size}>{t(`call.rttSizes.${size}`)}</option>)}
        </select></label>
      <label>{t("call.rttColor")}
        <select value={style.color} onChange={(event) => setStyle({ ...style, color: event.target.value as RttStyle["color"] })}>
          {RTT_COLORS.map((color) => <option key={color} value={color}>{t(`call.rttColors.${color}`)}</option>)}
        </select></label>
    </div>}
    <ol className="bc-call-rtt-feed" aria-live="polite">
      {feed.map((line, index) => <li key={index}><strong>{nameOf(line.participant)}</strong> {line.text}</li>)}
    </ol>
    {typing.length > 0 && <ul className="bc-call-rtt-typing" aria-live="polite">
      {typing.map(([id, draft]) => <li key={id}><strong>{t("call.rttTyping", { name: nameOf(id) })}</strong> {draft}</li>)}
    </ul>}
    {canType && <textarea aria-label={t("call.rttType")} placeholder={t("call.rttType")} value={text} maxLength={MAX_RTT_TEXT}
      onChange={(event) => change(event.target.value)}
      onKeyDown={(event) => { if (event.key === "Enter" && !event.shiftKey) { event.preventDefault(); finish(text); } }} />}
  </aside>;
  if (!popped) return panel;
  return <>
    <aside className="bc-call-chat bc-call-rtt" aria-label={t("call.rtt")}>
      <header><h2>{t("call.rtt")}</h2></header>
      <p className="bc-call-rtt-elsewhere">{t("call.rttInWindow")}</p>
      <button type="button" onClick={() => { popped.win.close(); setPopped(null); }}>{t("call.rttBack")}</button>
    </aside>
    {createPortal(panel, popped.root)}
  </>;
}
