import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { dateTimeFormat } from "../../dateFormats";
import { ApiError } from "../../api/client";
import type { WebhookTarget } from "../../api/webhooks";
import { workflowsApi, type Workflow, type WorkflowDraft } from "../../api/workflows";
import { api } from "../../api/client";
import { useSession } from "../../store/session";
import { PeoplePicker } from "./ChatPeople";
import { EmojiGlyph } from "./EmojiGlyph";
import { EmojiPicker } from "./EmojiPicker";
import { isCustomEmoji, useCustomEmojis } from "../../api/customEmojis";
import "../calendar/CalendarWorkspace.css";
import "./ChatWorkspace.css";
import "./WorkflowsDialog.css";

const EVERY_DAY = 0b1111111;
const WORK_DAYS = 0b0011111;
const clock = (minute: number) => `${String(Math.floor(minute / 60)).padStart(2, "0")}:${String(minute % 60).padStart(2, "0")}`;
const minuteOf = (time: string) => { const [hour, minute] = time.split(":").map(Number); return (hour ?? 0) * 60 + (minute ?? 0); };
/** 2024-01-01 was a Monday. */
const weekdayName = (language: string, day: number) => dateTimeFormat(language, { weekday: "short", timeZone: "UTC" }).format(Date.UTC(2024, 0, 1 + day));

/** Ready-made workflows to start from (T-915); their names and texts are in the language files. */
const TEMPLATES: { key: string; part: Partial<WorkflowDraft>; toMyself?: boolean }[] = [
  { key: "standup", part: { start: 0, weekdays: WORK_DAYS, dayOfMonth: null, minuteOfDay: 540 } },
  { key: "weekly", part: { start: 0, weekdays: 1, dayOfMonth: null, minuteOfDay: 540 } },
  { key: "monthly", part: { start: 0, weekdays: 0, dayOfMonth: 28, minuteOfDay: 960 } },
  { key: "todo", part: { start: 1, emoji: "📌", anyone: false, firstOnly: false }, toMyself: true },
  { key: "ticket", part: { start: 1, emoji: "🎫", anyone: true, firstOnly: true } },
  { key: "leave", part: { start: 2, anyone: true } },
  { key: "answer", part: { start: 3 } },
];

/**
 * My workflows of one chat or channel (T-911; Microsoft Support "Use Workflows from a message in Teams", read 2026-12-22: "Send a weekly
 * reminder at 9AM to my team"; Edit, Turn on, Turn off, Delete): a message posted on chosen weekdays or a day of the month, as me.
 */
export function WorkflowsDialog({ target, places = [], start = 0, onClose }: { target: WebhookTarget; onClose: () => void;
  /** What a new workflow starts with. */
  start?: WorkflowDraft["start"];
  /** Where a message can be forwarded: `<chat id>` or `channel:<team id>:<channel id>`. My own chat is always offered. */
  places?: { id: string; title: string }[] }) {
  const { t, i18n } = useTranslation();
  const queryClient = useQueryClient();
  const timeZone = useSession((s) => s.settings.timeZone) ?? Intl.DateTimeFormat().resolvedOptions().timeZone;
  const key = ["workflows", target];
  const mine = useQuery({ queryKey: key, queryFn: () => workflowsApi.mine(target) });
  const self = useQuery({ queryKey: ["chat", "self"], queryFn: api.selfConversation });
  const fresh: WorkflowDraft = { name: "", text: "", weekdays: WORK_DAYS, dayOfMonth: null, minuteOfDay: 540, timeZone,
    start, emoji: null, keywords: null, firstOnly: false, anyone: false, forwardConversationId: null, forwardTeamId: null, forwardChannelId: null };
  const [draft, setDraft] = useState<WorkflowDraft>(fresh);
  const [editing, setEditing] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [picking, setPicking] = useState(false);
  const [template, setTemplate] = useState("");
  const [sharing, setSharing] = useState<string | null>(null);
  const myId = useSession((s) => s.me?.userId);
  const change = (part: Partial<WorkflowDraft>) => setDraft((current) => ({ ...current, ...part }));
  const run = async (work: () => Promise<unknown>) => {
    setError(null);
    setBusy(true);
    try {
      await work();
      await queryClient.invalidateQueries({ queryKey: ["workflows"] });
    } catch (e) {
      setError(e instanceof ApiError && e.title ? e.title : t("error.generic"));
    } finally {
      setBusy(false);
    }
  };
  const useTemplate = (key: string) => {
    setTemplate(key);
    const chosen = TEMPLATES.find((item) => item.key === key);
    setDraft(chosen ? { ...fresh, ...chosen.part, name: t(`workflows.template.${key}.name`), text: t(`workflows.template.${key}.text`, { defaultValue: "" }),
      keywords: chosen.part.start === 2 ? t(`workflows.template.${key}.keywords`) : null,
      forwardConversationId: chosen.toMyself ? self.data?.id ?? null : null } : fresh);
  };
  const others = editing ? mine.data?.find((item) => item.id === editing && item.ownerId !== myId) : undefined;
  const done = () => { setTemplate(""); setDraft(fresh); setEditing(null); };
  const when = (zone: string) => dateTimeFormat(i18n.language, { dateStyle: "medium", timeStyle: "short", timeZone: zone });
  const forwardTo = (item: WorkflowDraft) => item.forwardChannelId ? `channel:${item.forwardTeamId}:${item.forwardChannelId}` : item.forwardConversationId ?? "";
  const here = "conversationId" in target ? target.conversationId : `channel:${target.teamId}:${target.channelId}`;
  const destinations = [...(self.data ? [{ id: self.data.id, title: t("workflows.myself") }] : []), ...places.filter((place) => place.id !== self.data?.id && place.id !== here)];
  const placeName = (id: string) => destinations.find((place) => place.id === id)?.title ?? t("workflows.elsewhere");
  const chooseForward = (id: string) => {
    const [, teamId, channelId] = id.startsWith("channel:") ? id.split(":") : [];
    change({ forwardConversationId: id && !channelId ? id : null, forwardTeamId: teamId ?? null, forwardChannelId: channelId ?? null });
  };
  const library = useCustomEmojis((mine.data ?? []).some((item) => item.emoji !== null && isCustomEmoji(item.emoji)));
  const emojiName = (value: string) => {
    if (!isCustomEmoji(value)) return value;
    const name = library?.emojis.find((item) => item.key === value)?.name;
    return name ? `:${name}:` : t("emoji.customOne");
  };
  const schedule = (item: Workflow) => item.start !== 0 ? [item.start === 3 ? t("workflows.whenRun") : item.start === 1 ? t(item.anyone ? "workflows.whenAnyone" : "workflows.whenI", { emoji: emojiName(item.emoji ?? "") })
    : t(item.anyone ? "workflows.whenAnyoneSays" : "workflows.whenISay", { words: item.keywords ?? "" }),
    forwardTo(item) ? t("workflows.forwards", { place: placeName(forwardTo(item)) }) : t("workflows.replies")].join(" → ") : item.dayOfMonth !== null ? t("workflows.onDay", { day: item.dayOfMonth, time: clock(item.minuteOfDay) })
    : item.weekdays === EVERY_DAY ? t("workflows.everyDay", { time: clock(item.minuteOfDay) })
      : t("workflows.onDays", { time: clock(item.minuteOfDay), days: [0, 1, 2, 3, 4, 5, 6].filter((day) => (item.weekdays >> day) & 1).map((day) => weekdayName(i18n.language, day)).join(", ") });
  const reaction = draft.start === 1;
  const answers = draft.start !== 0;
  const ready = draft.name.trim() !== "" && (draft.text.trim() !== "" || (answers && forwardTo(draft) !== ""))
    && (reaction ? draft.emoji !== null : draft.start === 3 ? true : answers ? (draft.keywords ?? "").replaceAll(",", "").trim() !== "" : draft.dayOfMonth !== null || draft.weekdays > 0);
  return (
    <div className="bc-meeting-dialog bc-workflows" role="dialog" aria-label={t("workflows.title")} onKeyDown={(e) => { if (e.key === "Escape") onClose(); }}>
      <h2>{t("workflows.title")}</h2>
      <p>{t("workflows.intro")}</p>
      <form className="bc-workflow-form" onSubmit={(e) => {
        e.preventDefault();
        void run(async () => { await (editing ? workflowsApi.update(editing, draft) : workflowsApi.create(target, draft)); done(); });
      }}>
        {!editing && <label>{t("workflows.fromTemplate")}<select value={template} onChange={(e) => useTemplate(e.target.value)}>
          <option value="">{t("workflows.blank")}</option>
          {TEMPLATES.filter((item) => !item.toMyself || self.data).map((item) => <option key={item.key} value={item.key}>{t(`workflows.template.${item.key}.name`)}</option>)}</select></label>}
        {others && <p role="note">{t("workflows.takeOver", { name: others.ownerName })}</p>}
        <label>{t("workflows.name")}<input value={draft.name} maxLength={80} autoFocus onChange={(e) => change({ name: e.target.value })} /></label>
        <label>{t("workflows.start")}<select value={draft.start} onChange={(e) => change({ start: Number(e.target.value) as WorkflowDraft["start"] })}>
          <option value={0}>{t("workflows.startSchedule")}</option><option value={1}>{t("workflows.startReaction")}</option><option value={2}>{t("workflows.startKeyword")}</option><option value={3}>{t("workflows.startMessage")}</option></select></label>
        {answers && <>
          {draft.start === 3 && <p>{t("workflows.messageHint")}</p>}
          {draft.start === 2 && <label>{t("workflows.keywords")}<input value={draft.keywords ?? ""} maxLength={300} placeholder={t("workflows.keywordsHint")}
            onChange={(e) => change({ keywords: e.target.value })} /></label>}
          {reaction && <div className="bc-workflow-emoji" onKeyDown={(e) => { if (e.key === "Enter" && e.target instanceof HTMLInputElement) e.preventDefault(); /* searching, not saving */ }}><span id="bc-workflow-emoji">{t("workflows.emoji")}</span>
            <button type="button" aria-labelledby="bc-workflow-emoji" aria-describedby="bc-workflow-emoji-now" aria-expanded={picking} onClick={() => setPicking((open) => !open)}>
              <span id="bc-workflow-emoji-now">{draft.emoji ? <EmojiGlyph value={draft.emoji} /> : t("workflows.chooseEmoji")}</span></button>
            {picking && <EmojiPicker custom label={t("workflows.chooseEmoji")} onClose={() => setPicking(false)} onPick={(emoji) => { change({ emoji }); setPicking(false); }} />}</div>}
          {draft.start !== 3 && <div className="bc-workflow-when">
            <label>{t("workflows.who")}<select value={draft.anyone ? "anyone" : "me"} onChange={(e) => change({ anyone: e.target.value === "anyone" })}>
              <option value="me">{t("workflows.onlyMe")}</option><option value="anyone">{t("workflows.anyone")}</option></select></label>
            {reaction && <label>{t("workflows.often")}<select value={draft.firstOnly ? "first" : "each"} onChange={(e) => change({ firstOnly: e.target.value === "first" })}>
              <option value="each">{t("workflows.eachPerson")}</option><option value="first">{t("workflows.firstOnly")}</option></select></label>}
          </div>}
          <label>{t("workflows.then")}<select value={forwardTo(draft)} onChange={(e) => chooseForward(e.target.value)}>
            <option value="">{t("workflows.replyHere")}</option>
            {forwardTo(draft) && !destinations.some((place) => place.id === forwardTo(draft)) && <option value={forwardTo(draft)}>{t("workflows.elsewhere")}</option>}
            {destinations.map((place) => <option key={place.id} value={place.id}>{t("workflows.forwardTo", { place: place.title })}</option>)}</select></label>
        </>}
        <label>{t(answers && forwardTo(draft) ? "workflows.textOptional" : "workflows.text")}<textarea value={draft.text} rows={3} maxLength={4000} onChange={(e) => change({ text: e.target.value })} /></label>
        {!answers && <><div className="bc-workflow-when">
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
        <p>{t("workflows.zone", { zone: draft.timeZone })}</p></>}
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
          {item.text && <p>{item.text}</p>}
          <p>{schedule(item)}{item.nextRunAt && <> · {t("workflows.next", { when: when(item.timeZone).format(new Date(item.nextRunAt)) })}</>}</p>
          {item.ownerId !== myId && <p>{t("workflows.postsAs", { name: item.ownerName })}</p>}
          {item.coOwners.length > 0 && <p>{t("workflows.coOwnedBy", { names: item.coOwners.map((person) => person.displayName).join(", ") })}</p>}
          {item.lastRunFailed && <p role="note">{t(item.enabled ? "workflows.failed" : "workflows.failedOff")}</p>}
          <div className="bc-workflow-actions">
            <button type="button" disabled={busy} onClick={() => { setError(null); setEditing(item.id);
              setDraft({ name: item.name, text: item.text, weekdays: item.weekdays, dayOfMonth: item.dayOfMonth, minuteOfDay: item.minuteOfDay, timeZone: item.timeZone,
                start: item.start, emoji: item.emoji, keywords: item.keywords, firstOnly: item.firstOnly, anyone: item.anyone, forwardConversationId: item.forwardConversationId,
                forwardTeamId: item.forwardTeamId, forwardChannelId: item.forwardChannelId }); }}>{t("workflows.edit")}</button>
            <button type="button" disabled={busy} onClick={() => void run(() => workflowsApi.setEnabled(item.id, !item.enabled))}>{t(item.enabled ? "workflows.turnOff" : "workflows.turnOn")}</button>
            <button type="button" disabled={busy} aria-expanded={sharing === item.id} onClick={() => setSharing(sharing === item.id ? null : item.id)}>{t("workflows.coOwners")}</button>
            <button type="button" disabled={busy} onClick={() => { if (window.confirm(t("workflows.confirmDelete", { name: item.name })))
              void run(async () => { await workflowsApi.remove(item.id); if (editing === item.id) done(); }); }}>{t("workflows.delete")}</button>
          </div>
          {sharing === item.id && <div role="group" aria-label={t("workflows.coOwners")}>
            <p>{t("workflows.coOwnersHint")}</p>
            <PeoplePicker search={api.people} chosen={item.coOwners.map((person) => ({ ...person, email: null, isGuest: false }))} exclude={[item.ownerId]}
              onChange={(people) => void run(() => workflowsApi.setCoOwners(item.id, people.map((person) => person.userId)))} />
          </div>}
        </li>)}
      </ul>
      {mine.data?.length === 0 && <p>{t("workflows.none")}</p>}
      <div className="bc-meeting-actions"><button type="button" onClick={onClose}>{t("call.dismiss")}</button></div>
    </div>
  );
}
