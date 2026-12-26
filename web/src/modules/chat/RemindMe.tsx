import { ClockCircleOutlined } from "@ant-design/icons";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { named } from "../../layout/iconTips";
import { dateFormat, fromLocalInput, localInput, readerTime, readerWeekday } from "../../format";
import { intoView } from "./intoView";

/** Told in this tab when a reminder was set here, so the Reminders view refreshes at once (other devices hear it from the server). */
export const REMINDERS_CHANGED_EVENT = "bc:reminders-changed";

/** When each preset falls, from <paramref name="now"/> in the person's own clock: later today is two hours on, tomorrow and next week at 09:00. */
export function reminderPresets(now: Date): { key: "now" | "laterToday" | "tomorrow" | "nextWeek"; at: Date }[] {
  const later = new Date(now.getTime() + 2 * 60 * 60 * 1000);
  // Next week: the coming Monday (a week on when today is Monday).
  const toMonday = ((8 - readerWeekday(now)) % 7) || 7;
  return [
    { key: "now", at: now },
    ...(later < readerTime(now, 1, 0) ? [{ key: "laterToday" as const, at: later }] : []),
    { key: "tomorrow", at: readerTime(now, 1, 9 * 60) },
    { key: "nextWeek", at: readerTime(now, toMonday, 9 * 60) },
  ];
}

export function useWhen() {
  const { i18n } = useTranslation();
  return (iso: string) => dateFormat(i18n.language, { dateStyle: "medium", timeStyle: "short" }).format(new Date(iso));
}

/** "Remind me": a button on a message that opens the preset times and a custom date and time. */
/** `onSet` saves the reminder (the caller's API call, so this file stays free of the API client) and answers its due time. */
export function RemindMe({ onSet, label, editing = false, startOpen = false, onDone }: { onSet: (at: Date) => Promise<{ dueAt: string }>; label?: string; editing?: boolean;
  startOpen?: boolean; onDone?: () => void }) {
  const { t } = useTranslation();
  const when = useWhen();
  const [open, setOpen] = useState(startOpen);
  const [custom, setCustom] = useState<string | null>(null);
  const [status, setStatus] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  const set = async (at: Date) => {
    setError(null);
    try {
      const saved = await onSet(at);
      window.dispatchEvent(new Event(REMINDERS_CHANGED_EVENT));
      setStatus(t("reminders.setFor", { when: when(saved.dueAt) }));
      setOpen(false);
      setCustom(null);
      onDone?.();
    } catch {
      setError(t("reminders.setFailed"));
    }
  };

  return <span className="bc-remind">
    <button type="button" className="bc-chat-action" aria-expanded={open} {...(label ? {} : named(t(editing ? "reminders.edit" : "reminders.remindMe")))}
      onClick={() => setOpen((value) => !value)}>{label ?? <ClockCircleOutlined aria-hidden="true" />}</button>
    {open && <span ref={intoView} className="bc-remind-menu" role="group" aria-label={t(editing ? "reminders.edit" : "reminders.remindMe")}>
      {reminderPresets(new Date()).map((preset) => <button key={preset.key} type="button" className="bc-chat-action"
        onClick={() => void set(preset.at)}>{t(`reminders.preset.${preset.key}`)}</button>)}
      {custom === null
        ? <button type="button" className="bc-chat-action" onClick={() => setCustom(localInput(new Date(Date.now() + 60 * 60 * 1000)))}>{t("reminders.preset.custom")}</button>
        : <span className="bc-remind-custom">
          <label><span className="bc-chat-sr">{t("reminders.customLabel")}</span>
            <input type="datetime-local" value={custom} min={localInput(new Date())} onChange={(event) => setCustom(event.target.value)} /></label>
          <button type="button" className="bc-chat-action" disabled={!custom} onClick={() => void set(fromLocalInput(custom))}>{t("reminders.setCustom")}</button>
        </span>}
    </span>}
    {status && !open && <span className="bc-remind-status" role="status">{status}</span>}
    {error && <span className="bc-composer-error" role="alert">{error}</span>}
  </span>;
}
