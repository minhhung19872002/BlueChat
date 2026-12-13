import { Modal } from "antd";
import { useState } from "react";
import { useTranslation } from "react-i18next";

/**
 * Help (T-422; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14: "Open Help." F1 in the desktop app,
 * Ctrl+F1 in the web app): BlueChat's own short topics, found by words in their title or text, with the way to the keyboard
 * shortcuts and to the feedback form.
 */
export const HELP_TOPICS = ["chat", "channels", "calendar", "calls", "files", "activity", "status", "settings"] as const;

const fold = (text: string) => text.normalize("NFD").replace(/\p{M}/gu, "").replace(/đ/g, "d").replace(/Đ/g, "D").toLowerCase();

/** The topics whose title or text holds every typed word, ignoring case and accents. */
export function matchTopics(query: string, text: (topic: string) => string): string[] {
  const words = fold(query.trim()).split(/\s+/).filter(Boolean);
  return HELP_TOPICS.filter((topic) => words.every((word) => fold(text(topic)).includes(word)));
}

export function HelpDialog({ onClose, onShortcuts, onFeedback }: { onClose: () => void; onShortcuts: () => void; onFeedback?: () => void }) {
  const { t } = useTranslation();
  const [query, setQuery] = useState("");
  const shown = matchTopics(query, (topic) => `${t(`help.topics.${topic}.title`)} ${t(`help.topics.${topic}.body`)}`);
  return (
    <Modal open title={t("help.title")} onCancel={onClose} footer={null} width={560}>
      <div className="bc-help">
        <input className="bc-help-search" type="search" autoFocus value={query} aria-label={t("help.search")} placeholder={t("help.search")}
          onChange={(event) => setQuery(event.target.value)} />
        {shown.length === 0 ? <p className="bc-help-empty">{t("help.noResults")}</p> : <dl>
          {shown.map((topic) => <div key={topic}><dt>{t(`help.topics.${topic}.title`)}</dt><dd>{t(`help.topics.${topic}.body`)}</dd></div>)}
        </dl>}
        <div className="bc-help-actions">
          <button type="button" onClick={() => { onClose(); onShortcuts(); }}>{t("shell.shortcuts")}</button>
          {onFeedback && <button type="button" onClick={() => { onClose(); onFeedback(); }}>{t("shell.feedback")}</button>}
        </div>
      </div>
    </Modal>
  );
}
