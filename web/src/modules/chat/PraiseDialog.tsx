import { Modal } from "antd";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { dateFormat } from "../../format";
import { ApiError } from "../../api/errors";
import { PRAISE_BADGES, PRAISE_MAX_NOTE, PRAISE_MAX_PEOPLE, praiseApi, type NewPraise } from "../../api/praise";
import "./PraiseDialog.css";

/**
 * Praise (T-537). Microsoft Support "Send Praise to people in Microsoft Teams" (read 2026-12-14): choose a badge, the people it is
 * for, an optional note (up to 500 characters), "Select Preview", then Send (T-543); "All praises" shows what was sent and received over the last six months.
 */
export function PraiseDialog({ open, people, onSend, onClose }: {
  open: boolean;
  /** Who may get it here: the others in the chat or channel. */
  people: { userId: string; displayName: string }[];
  onSend: (praise: NewPraise, clientMessageId: string) => Promise<unknown>;
  onClose: () => void;
}) {
  const { t, i18n } = useTranslation();
  const [badge, setBadge] = useState<string | null>(null);
  const [chosen, setChosen] = useState<string[]>(people.length === 1 ? [people[0]!.userId] : []);
  const [note, setNote] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [showHistory, setShowHistory] = useState(false);
  const [previewing, setPreviewing] = useState(false);
  // One id per praise being written: pressing Send again after a failure does not send it twice.
  const [clientId, setClientId] = useState(() => crypto.randomUUID());
  const history = useQuery({ queryKey: ["praise", "history"], queryFn: praiseApi.history, enabled: open && showHistory });
  const valid = badge !== null && chosen.length > 0 && chosen.length <= PRAISE_MAX_PEOPLE;
  const send = async () => {
    if (!badge) return;
    setBusy(true);
    setError(null);
    try {
      await onSend({ badge, recipientIds: chosen, ...(note.trim() ? { note: note.trim() } : {}) }, clientId);
      setBadge(null); setChosen([]); setNote(""); setClientId(crypto.randomUUID()); setPreviewing(false);
      onClose();
    } catch (failure) {
      setError(failure instanceof ApiError ? failure.title : t("people.failed"));
    } finally {
      setBusy(false);
    }
  };
  const date = dateFormat(i18n.language, { dateStyle: "medium" });
  const glyph = (key: string) => PRAISE_BADGES.find((b) => b.key === key)?.glyph ?? "";
  return (
    <Modal open={open} title={t("praise.title")} onCancel={onClose} okText={previewing ? t("praise.send") : t("praise.preview")} cancelText={t("poll.cancel")}
      okButtonProps={{ disabled: !valid, loading: busy }} onOk={() => { if (previewing) void send(); else setPreviewing(true); }} destroyOnHidden>
      {previewing && badge ? <section className="bc-praise-preview" aria-label={t("praise.previewTitle")}>
        <p className="bc-praise-preview-badge"><span aria-hidden="true">{glyph(badge)}</span> {t(`praise.badge_${badge}`)}</p>
        <p>{t("praise.previewFor", { names: people.filter((p) => chosen.includes(p.userId)).map((p) => p.displayName).join(", ") })}</p>
        {note.trim() && <q>{note.trim()}</q>}
        <button type="button" onClick={() => setPreviewing(false)}>{t("praise.edit")}</button>
      </section> : <>
      <fieldset className="bc-praise-badges">
        <legend>{t("praise.badge")}</legend>
        {PRAISE_BADGES.map((item) => (
          <label key={item.key} className={badge === item.key ? "is-chosen" : undefined}>
            <input type="radio" name="bc-praise-badge" value={item.key} checked={badge === item.key} onChange={() => setBadge(item.key)} />
            <span aria-hidden="true">{item.glyph}</span>{t(`praise.badge_${item.key}`)}
          </label>
        ))}
      </fieldset>
      <fieldset className="bc-praise-people">
        <legend>{t("praise.forWhom")}</legend>
        {people.map((person) => (
          <label key={person.userId}>
            <input type="checkbox" checked={chosen.includes(person.userId)}
              onChange={(event) => setChosen((current) => event.target.checked ? [...current, person.userId] : current.filter((id) => id !== person.userId))} />
            {person.displayName}
          </label>
        ))}
      </fieldset>
      <label className="bc-praise-note">{t("praise.note")}
        <textarea value={note} maxLength={PRAISE_MAX_NOTE} rows={3} onChange={(event) => setNote(event.target.value)} />
        <small>{t("praise.noteLeft", { count: PRAISE_MAX_NOTE - note.length })}</small>
      </label>
      </>}
      {error && <p role="alert">{error}</p>}
      <button type="button" aria-expanded={showHistory} onClick={() => setShowHistory((value) => !value)}>{t("praise.history")}</button>
      {showHistory && <ul className="bc-praise-history">
        {history.data?.length === 0 && <li>{t("praise.historyEmpty")}</li>}
        {(history.data ?? []).map((item) => (
          <li key={item.id}>
            <span aria-hidden="true">{glyph(item.badge)}</span> {t(`praise.badge_${item.badge}`)}
            {" · "}{t("praise.fromTo", { from: item.senderName ?? "", to: item.recipients.map((p) => p.displayName).join(", ") })}
            {" · "}<time dateTime={item.at}>{date.format(new Date(item.at))}</time>
            {item.note && <q>{item.note}</q>}
          </li>
        ))}
      </ul>}
    </Modal>
  );
}
