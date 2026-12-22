import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import type { WebhookTarget } from "../../api/webhooks";
import { workflowsApi, type Workflow, type WorkflowDraft } from "../../api/workflows";
import { useSession } from "../../store/session";
import "../calendar/CalendarWorkspace.css";
import "./WorkflowsDialog.css";

const EVERY_DAY = 0b1111111;
const WORK_DAYS = 0b0011111;
const clock = (minute: number) => `${String(Math.floor(minute / 60)).padStart(2, "0")}:${String(minute % 60).padStart(2, "0")}`;
const minuteOf = (time: string) => { const [hour, minute] = time.split(":").map(Number); return (hour ?? 0) * 60 + (minute ?? 0); };
/** 2024-01-01 was a Monday. */
const weekdayName = (language: string, day: number) => new Intl.DateTimeFormat(language, { weekday: "short", timeZone: "UTC" }).format(Date.UTC(2024, 0, 1 + day));

/**
 * My workflows of one chat or channel (T-911; Microsoft Support "Use Workflows from a message in Teams", read 2026-12-22: "Send a weekly
 * reminder at 9AM to my team"; Edit, Turn on, Turn off, Delete): a message posted on chosen weekdays or a day of the month, as me.
 */
export function WorkflowsDialog({ target, onClose }: { target: WebhookTarget; onClose: () => void }) {
  const { t, i18n } = useTranslation();
  const queryClient = useQueryClient();
  const timeZone = useSession((s) => s.settings.timeZone) ?? Intl.DateTimeFormat().resolvedOptions().timeZone;
  const key = ["workflows", target];
  const mine = useQuery({ queryKey: key, queryFn: () => workflowsApi.mine(target) });
  const fresh: WorkflowDraft = { name: "", text: "", weekdays: WORK_DAYS, dayOfMonth: null, minuteOfDay: 540, timeZone };
  const [draft, setDraft] = useState<WorkflowDraft>(fresh);
  const [editing, setEditing] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const change = (part: Partial<WorkflowDraft>) => setDraft((current) => ({ ...current, ...part }));
  const run = async (work: () => Promise<unknown>) => {
    setError(null);
    setBusy(true);
    try {
      await work();
      await queryClient.invalidateQueries({ queryKey: key });
    } catch (e) {
      setError(e instanceof ApiError && e.title ? e.title : t("error.generic"));
    } finally {
      setBusy(false);
    }
  };
  const done = () => { setDraft(fresh); setEditing(null); };
  const when = (zone: string) => new Intl.DateTimeFormat(i18n.language, { dateStyle: "medium", timeStyle: "short", timeZone: zone });
  const schedule = (item: Workflow) => item.dayOfMonth !== null ? t("workflows.onDay", { day: item.dayOfMonth, time: clock(item.minuteOfDay) })
    : item.weekdays === EVERY_DAY ? t("workflows.everyDay", { time: clock(item.minuteOfDay) })
      : t("workflows.onDays", { time: clock(item.minuteOfDay), days: [0, 1, 2, 3, 4, 5, 6].filter((day) => (item.weekdays >> day) & 1).map((day) => weekdayName(i18n.language, day)).join(", ") });
  const ready = draft.name.trim() !== "" && draft.text.trim() !== "" && (draft.dayOfMonth !== null || draft.weekdays > 0);
  return (
    <div className="bc-meeting-dialog bc-workflows" role="dialog" aria-label={t("workflows.title")} onKeyDown={(e) => { if (e.key === "Escape") onClose(); }}>
      <h2>{t("workflows.title")}</h2>
      <p>{t("workflows.intro")}</p>
      <form className="bc-workflow-form" onSubmit={(e) => {
        e.preventDefault();
        void run(async () => { await (editing ? workflowsApi.update(editing, draft) : workflowsApi.create(target, draft)); done(); });
      }}>
        <label>{t("workflows.name")}<input value={draft.name} maxLength={80} autoFocus onChange={(e) => change({ name: e.target.value })} /></label>
        <label>{t("workflows.text")}<textarea value={draft.text} rows={3} maxLength={4000} onChange={(e) => change({ text: e.target.value })} /></label>
        <div className="bc-workflow-when">
          <label>{t("workflows.repeat")}<select value={draft.dayOfMonth === null ? "week" : "month"}
            onChange={(e) => change(e.target.value === "month" ? { dayOfMonth: 1 } : { dayOfMonth: null, weekdays: draft.weekdays || WORK_DAYS })}>
            <option value="week">{t("workflows.weekly")}</option><option value="month">{t("workflows.monthly")}</option></select></label>
          {draft.dayOfMonth !== null && <label>{t("workflows.dayOfMonth")}<select value={draft.dayOfMonth} onChange={(e) => change({ dayOfMonth: Number(e.target.value) })}>
            {Array.from({ length: 31 }, (_, i) => <option key={i + 1} value={i + 1}>{i + 1}</option>)}</select></label>}
          <label>{t("workflows.time")}<input type="time" required value={clock(draft.minuteOfDay)} onChange={(e) => { if (e.target.value) change({ minuteOfDay: minuteOf(e.target.value) }); }} /></label>
        </div>
        {draft.dayOfMonth === null && <fieldset className="bc-workflow-days"><legend>{t("workflows.days")}</legend>
          {[0, 1, 2, 3, 4, 5, 6].map((day) => <label key={day}><input type="checkbox" checked={((draft.weekdays >> day) & 1) === 1}
            onChange={() => change({ weekdays: draft.weekdays ^ (1 << day) })} />{weekdayName(i18n.language, day)}</label>)}</fieldset>}
        {draft.dayOfMonth !== null && draft.dayOfMonth > 28 && <p>{t("workflows.shortMonth")}</p>}
        <p>{t("workflows.zone", { zone: draft.timeZone })}</p>
        <div className="bc-workflow-actions">
          <button type="submit" className="bc-primary" disabled={!ready || busy}>{t(editing ? "workflows.save" : "workflows.create")}</button>
          {editing && <button type="button" onClick={done}>{t("workflows.cancelEdit")}</button>}
        </div>
      </form>
      {error && <p role="alert">{error}</p>}
      {mine.isError && <p role="alert">{t("error.generic")}</p>}
      <ul className="bc-workflow-list" aria-label={t("workflows.yours")}>
        {(mine.data ?? []).map((item) => <li key={item.id}>
          <p><strong>{item.name}</strong> · {t(item.enabled ? "workflows.on" : "workflows.off")}</p>
          <p>{item.text}</p>
          <p>{schedule(item)}{item.nextRunAt && <> · {t("workflows.next", { when: when(item.timeZone).format(new Date(item.nextRunAt)) })}</>}</p>
          {item.lastRunFailed && <p role="note">{t(item.enabled ? "workflows.failed" : "workflows.failedOff")}</p>}
          <div className="bc-workflow-actions">
            <button type="button" disabled={busy} onClick={() => { setError(null); setEditing(item.id);
              setDraft({ name: item.name, text: item.text, weekdays: item.weekdays, dayOfMonth: item.dayOfMonth, minuteOfDay: item.minuteOfDay, timeZone: item.timeZone }); }}>{t("workflows.edit")}</button>
            <button type="button" disabled={busy} onClick={() => void run(() => workflowsApi.setEnabled(item.id, !item.enabled))}>{t(item.enabled ? "workflows.turnOff" : "workflows.turnOn")}</button>
            <button type="button" disabled={busy} onClick={() => { if (window.confirm(t("workflows.confirmDelete", { name: item.name })))
              void run(async () => { await workflowsApi.remove(item.id); if (editing === item.id) done(); }); }}>{t("workflows.delete")}</button>
          </div>
        </li>)}
      </ul>
      {mine.data?.length === 0 && <p>{t("workflows.none")}</p>}
      <div className="bc-meeting-actions"><button type="button" onClick={onClose}>{t("call.dismiss")}</button></div>
    </div>
  );
}
