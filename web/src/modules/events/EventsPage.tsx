import { useQueries, useQuery, useQueryClient } from "@tanstack/react-query";
import { Popconfirm } from "antd";
import { useMemo, useState } from "react";
import { useTranslation } from "react-i18next";
import { Link } from "react-router-dom";
import { dateTimeFormat } from "../../dateFormats";
import { meetingsApi, type Meeting } from "../../api/meetings";
import { RegistrationStatus, webinarLink, webinarsApi } from "../../api/webinars";
import { useSession } from "../../store/session";
import { SafeHtml } from "../chat/SafeHtml";
import { NewTownHallDialog } from "../webinars/NewTownHallDialog";
import { TownHallPresentersDialog } from "../webinars/TownHallPresentersDialog";
import { NewWebinarDialog } from "../webinars/NewWebinarDialog";
import "./EventsPage.css";

/** Meeting types the Events app holds (Domain MeetingType): webinars and town halls. */
export const EVENT_TYPES = { webinar: 4, townHall: 5 } as const;
const DAY = 86_400_000;
/** What the page starts with: the meetings API answers at most 62 days, so the month behind and the month ahead. */
export const WINDOW_DAYS = 31;

/** The spans to ask for, in days from now: the first one, then 62 more days for each time earlier or later events were asked for. */
export function eventSpans(earlier: number, later: number): [number, number][] {
  const step = 2 * WINDOW_DAYS;
  return [[-WINDOW_DAYS, WINDOW_DAYS],
    ...Array.from({ length: earlier }, (_, i): [number, number] => [-WINDOW_DAYS - step * (i + 1), -WINDOW_DAYS - step * i]),
    ...Array.from({ length: later }, (_, i): [number, number] => [WINDOW_DAYS + step * i, WINDOW_DAYS + step * (i + 1)])];
}

const STANDING: Record<number, string> = {
  [RegistrationStatus.Registered]: "webinar.insight.registered", [RegistrationStatus.Pending]: "webinar.insight.pending",
  [RegistrationStatus.Waitlisted]: "webinar.insight.waitlisted", [RegistrationStatus.Rejected]: "webinar.insight.rejected",
};

export const isEvent = (m: Meeting) => m.type === EVENT_TYPES.webinar || m.type === EVENT_TYPES.townHall;
/** Mine to manage: I organise it or I am on its staff (co-organiser or presenter, T-497). */
export const manages = (m: Meeting, me: string | undefined) => m.organizerId === me || m.eventStaff === true;

/**
 * Events (T-834; Message Center MC1227087, updated 2026-07-14: "A centralized Events hub to create, edit, and track events.";
 * "A redesigned Events home to help users discover and revisit events."; Microsoft Support "Get started with the Microsoft Teams
 * Events app", read 2026-12-21: "In the Manage tab, organizers can select a published or drafted event"; "In the Discover tab,
 * attendees can find events they're registered for, explore new events, and access recordings of past events"; "Create an event in
 * the Microsoft Teams Events app": "Events organized in both the Events app and Teams calendar will appear in the Events app").
 */
export default function EventsPage() {
  const { t, i18n } = useTranslation();
  const me = useSession((s) => s.me);
  const timeZone = useSession((s) => s.settings.timeZone) ?? Intl.DateTimeFormat().resolvedOptions().timeZone;
  const [tab, setTab] = useState<"manage" | "discover">("manage");
  // "Invited" and "Registered" (T-1043).
  const [only, setOnly] = useState<"all" | "registered" | "invited">("all");
  const [presentersOf, setPresentersOf] = useState<Meeting | null>(null);
  const [creating, setCreating] = useState<"webinar" | "townHall" | null>(null);
  const queryClient = useQueryClient();
  const now = useMemo(() => new Date(), []);
  const [earlier, setEarlier] = useState(0);
  const [later, setLater] = useState(0);
  const at = (days: number) => new Date(now.getTime() + days * DAY);
  const spans = eventSpans(earlier, later);
  const parts = useQueries({ queries: spans.map(([from, to]) => ({
    queryKey: ["events", now.toISOString(), from, to],
    queryFn: () => meetingsApi.list(at(from), at(to)),
  })) });
  const loadingMore = parts.slice(1).some((part) => part.isLoading);
  const refresh = () => void queryClient.invalidateQueries({ queryKey: ["events"] });
  // "explore new events" (T-863): the organisation's published webinars, and town halls shown there (T-1042), I am not in yet.
  const discoverable = useQuery({ queryKey: ["events", "discover"], queryFn: webinarsApi.discover, enabled: tab === "discover", staleTime: 60_000 });

  // "Catch up on past events" (T-1044): the organisation's past town halls with a published recording.
  const catchUp = useQuery({ queryKey: ["events", "discover-past"], queryFn: webinarsApi.discoverPast, enabled: tab === "discover", staleTime: 60_000 });

  // One running across the edge of two spans is in both.
  const all = [...new Map(parts.flatMap((part) => part.data ?? []).filter(isEvent).map((m) => [`${m.id}-${m.occurrenceStart ?? ""}`, m])).values()];
  const mine = all.filter((m) => manages(m, me?.userId));
  const invited = all.filter((m) => !manages(m, me?.userId) && !m.cancelled);
  // "Until an event is published, it will remain a draft" (T-860): drafts first, under their own heading.
  const drafts = tab === "manage" ? mine.filter((m) => m.eventDraft && !m.cancelled).sort((a, b) => a.startAt.localeCompare(b.startAt)) : [];
  const shown = (tab === "manage" ? mine : invited.filter((m) => only === "all" || (only === "registered") === (m.registered === true))).filter((m) => !drafts.includes(m));
  const upcoming = shown.filter((m) => new Date(m.endAt) >= now).sort((a, b) => a.startAt.localeCompare(b.startAt));
  const past = shown.filter((m) => new Date(m.endAt) < now).sort((a, b) => b.startAt.localeCompare(a.startAt));
  const when = (m: Meeting) => dateTimeFormat(i18n.language, { dateStyle: "medium", timeStyle: "short", timeZone }).format(new Date(m.startAt));
  const day = dateTimeFormat(i18n.language, { dateStyle: "medium", timeZone });
  const cancel = async (m: Meeting) => { await meetingsApi.cancel(m.id); refresh(); };
  const [failed, setFailed] = useState<string | null>(null);
  // "More options > Save as template" (T-862): "Add a template name and description so you can identify it later."
  const [templateOf, setTemplateOf] = useState<Meeting | null>(null);
  const [templateName, setTemplateName] = useState("");
  const [templateText, setTemplateText] = useState("");
  const [savedTemplate, setSavedTemplate] = useState<string | null>(null);
  // "Edit … templates from here": an event saved over one of my templates of the same kind (T-974).
  const [replacing, setReplacing] = useState<string | null>(null);
  const templates = useQuery({ queryKey: ["event-templates"], queryFn: webinarsApi.templates, enabled: templateOf !== null, staleTime: 60_000 });
  const replaceable = (templates.data ?? []).filter((item) => (item.settings !== null) === (templateOf?.type === EVENT_TYPES.webinar));
  const saveTemplate = () => {
    if (!templateOf || !templateName.trim()) return;
    setFailed(null);
    void webinarsApi.saveTemplate(templateOf.id, templateName.trim(), templateText, templateOf.type !== EVENT_TYPES.webinar, replacing)
      .then((saved) => { setTemplateOf(null); setSavedTemplate(saved.name); void queryClient.invalidateQueries({ queryKey: ["event-templates"] }); })
      .catch((e: unknown) => setFailed(e instanceof Error && e.message ? e.message : t("events.failed")));
  };
  const [copied, setCopied] = useState<Meeting | null>(null);
  const duplicate = (m: Meeting) => {
    setFailed(null);
    void webinarsApi.duplicate(m.id).then(refresh).catch((e: unknown) => setFailed(e instanceof Error && e.message ? e.message : t("events.failed")));
  };

  const row = (m: Meeting, isPast: boolean) => {
    const webinar = m.type === EVENT_TYPES.webinar;
    const link = webinar ? `/webinar/${m.joinCode}` : `/meet/${m.joinCode}`;
    return <li key={`${m.id}-${m.occurrenceStart ?? ""}`} className="bc-event-row">
      <span className="bc-event-kind">{t(webinar ? "events.webinar" : "events.townHall")}</span>
      <span className="bc-event-title">{m.title}{m.cancelled && <em> · {t("events.cancelled")}</em>}</span>
      <span className="bc-event-when">{when(m)}</span>
      <span className="bc-event-actions">
        {!m.cancelled && <Link to={link}>{isPast ? t("events.revisit") : t("events.open")}</Link>}
        {!m.cancelled && isPast && m.publishedRecordingId && <Link to={`/recordings/${m.publishedRecordingId}`}>{t("events.watchRecording")}</Link>}
        {!m.cancelled && <button type="button" onClick={() => void navigator.clipboard?.writeText(webinar ? webinarLink(m.joinCode) : `${window.location.origin}/meet/${m.joinCode}`)}>
          {t("events.copyLink")}</button>}
        {/* "More options > Duplicate" (T-861): the organiser's events, past ones too. */}
        {tab === "manage" && m.organizerId === me?.userId && <>
          {!webinar && !isPast && !m.cancelled && <button type="button" onClick={() => setPresentersOf(m)}>{t("webinar.externalPresenters")}</button>}
          {/* A town hall has no draft: its copy is the form filled in, for a new day (T-1016). */}
          <button type="button" onClick={() => webinar ? duplicate(m) : setCopied(m)}>{t("events.duplicate")}</button>
          <button type="button" onClick={() => { setTemplateOf(m); setReplacing(null); setSavedTemplate(null); setTemplateName(m.title); setTemplateText(""); }}>{t("events.saveAsTemplate")}</button>
        </>}
        {tab === "manage" && !isPast && !m.cancelled && m.organizerId === me?.userId &&
          <Popconfirm title={t("events.cancelConfirm", { title: m.title })} okText={t("events.cancelEvent")} cancelText={t("events.keep")} onConfirm={() => cancel(m)}>
            <button type="button">{t("events.cancelEvent")}</button>
          </Popconfirm>}
      </span>
    </li>;
  };
  // Those already listed among mine have their recording there.
  const caughtUp = (catchUp.data ?? []).filter((item) => !all.some((m) => m.id === item.meetingId));
  const list = (label: string, items: Meeting[], isPast: boolean) => <section aria-label={label}>
    <h2>{label}</h2>
    {items.length === 0 ? <p className="bc-event-none">{t("events.none")}</p> : <ul>{items.map((m) => row(m, isPast))}</ul>}
  </section>;

  return <main className="bc-events" aria-label={t("nav.events")}>
    <header>
      <h1>{t("nav.events")}</h1>
      <div className="bc-events-create">
        {me?.webinars !== false && <button type="button" className="bc-primary" onClick={() => setCreating("webinar")}>{t("webinar.new")}</button>}
        {me?.townHalls !== false && <button type="button" className="bc-primary" onClick={() => setCreating("townHall")}>{t("townHall.new")}</button>}
      </div>
    </header>
    <div role="tablist" className="bc-events-tabs">
      <button type="button" role="tab" aria-selected={tab === "manage"} onClick={() => setTab("manage")}>{t("events.manage")}</button>
      <button type="button" role="tab" aria-selected={tab === "discover"} onClick={() => setTab("discover")}>{t("events.discover")}</button>
    </div>
    <div role="tabpanel">
      {parts[0]!.isLoading ? <p>{t("events.loading")}</p> : parts.some((part) => part.isError) ? <p role="alert">{t("events.failed")}</p> : <>
        {failed && <p role="alert">{failed}</p>}
        {savedTemplate && <p role="status">{t("events.templateSaved", { name: savedTemplate })}</p>}
        {templateOf && <form className="bc-event-template" aria-label={t("events.saveAsTemplate")} onSubmit={(event) => { event.preventDefault(); saveTemplate(); }}>
          {replaceable.length > 0 && <label>{t("events.templateSaveTo")}<select value={replacing ?? ""} onChange={(e) => {
            const chosen = replaceable.find((item) => item.id === e.target.value);
            setReplacing(chosen?.id ?? null);
            setTemplateName(chosen?.name ?? templateOf.title);
            setTemplateText(chosen?.description ?? "");
          }}>
            <option value="">{t("events.templateNew")}</option>
            {replaceable.map((item) => <option key={item.id} value={item.id}>{t("events.templateReplace", { name: item.name })}</option>)}
          </select></label>}
          <label>{t("events.templateName")}<input value={templateName} maxLength={100} onChange={(e) => setTemplateName(e.target.value)} /></label>
          <label>{t("events.templateDescription")}<input value={templateText} maxLength={500} onChange={(e) => setTemplateText(e.target.value)} /></label>
          <button type="button" onClick={() => setTemplateOf(null)}>{t("chat.cancel")}</button>
          <button type="submit" className="bc-primary" disabled={!templateName.trim()}>{t("events.saveTemplate")}</button>
        </form>}
        {drafts.length > 0 && list(t("events.drafts"), drafts, false)}
        {tab === "discover" && <label className="bc-events-filter">{t("events.filter")}
          <select value={only} onChange={(e) => setOnly(e.target.value as typeof only)}>
            {(["all", "registered", "invited"] as const).map((v) => <option key={v} value={v}>{t(`events.filterBy.${v}`)}</option>)}
          </select></label>}
        {list(t("events.upcoming"), upcoming, false)}
        <button type="button" className="bc-events-more" disabled={loadingMore} onClick={() => setLater((n) => n + 1)}>{t("events.showLater")}</button>
        {list(t("events.past"), past, true)}
        <button type="button" className="bc-events-more" disabled={loadingMore} onClick={() => setEarlier((n) => n + 1)}>{t("events.showEarlier")}</button>
        {tab === "discover" && (() => {
          const known = new Set(all.map((m) => m.id));
          const more = (discoverable.data ?? []).filter((item) => !known.has(item.meetingId));
          const format = dateTimeFormat(i18n.language, { dateStyle: "medium", timeStyle: "short", timeZone });
          return <section aria-label={t("events.moreEvents")}>
            <h2>{t("events.moreEvents")}</h2>
            {discoverable.isError ? <p role="alert">{t("events.failed")}</p> : more.length === 0 ? <p className="bc-event-none">{t("events.none")}</p>
              : <ul>{more.map((item) => {
                const townHall = item.type === EVENT_TYPES.townHall;
                // Waiting for the organiser or for a seat, or turned down: not to register again.
                const standing = item.myRegistration === null || item.myRegistration === undefined ? undefined : STANDING[item.myRegistration];
                return <li key={item.meetingId} className="bc-event-row">
                <span className="bc-event-kind">{t(townHall ? "events.townHall" : "events.webinar")}</span>
                <span className="bc-event-title">{item.title}<em> · {item.organizerName}{standing && ` · ${t(standing)}`}</em></span>
                <span className="bc-event-when">{item.live ? t("events.live") : format.format(new Date(item.startAt))}</span>
                <span className="bc-event-actions"><Link to={townHall ? `/meet/${item.joinCode}` : `/webinar/${item.joinCode}`}>
                  {t(townHall ? item.live ? "events.watch" : "events.open" : item.registrationOpen && !standing ? "events.register" : "events.open")}</Link></span>
                {/* "Select an event to view its details": here without leaving the list. */}
                {item.descriptionHtml && <details className="bc-event-details"><summary>{t("events.details")}</summary>
                  <SafeHtml className="bc-message-body" html={item.descriptionHtml} /></details>}
              </li>;
              })}</ul>}
          </section>;
        })()}
        {tab === "discover" && (catchUp.isError || caughtUp.length > 0) && <section aria-label={t("events.catchUp")}>
          <h2>{t("events.catchUp")}</h2>
          {catchUp.isError ? <p role="alert">{t("events.failed")}</p> : <ul>{caughtUp.map((item) => <li key={item.meetingId} className="bc-event-row">
            <span className="bc-event-kind">{t("events.townHall")}</span>
            <span className="bc-event-title">{item.title}<em> · {item.organizerName}</em></span>
            <span className="bc-event-when">{dateTimeFormat(i18n.language, { dateStyle: "medium", timeStyle: "short", timeZone }).format(new Date(item.startAt))}</span>
            <span className="bc-event-actions"><Link to={`/recordings/${item.recordingId}`}>{t("events.watchRecording")}</Link></span>
          </li>)}</ul>}
        </section>}
        <p className="bc-event-none">{loadingMore ? t("events.loading") : t("events.window", {
          from: day.format(at(-WINDOW_DAYS * (1 + 2 * earlier))), to: day.format(at(WINDOW_DAYS * (1 + 2 * later))) })}</p>
      </>}
    </div>
    {creating === "webinar" && <NewWebinarDialog day={now} timeZone={timeZone} onClose={() => setCreating(null)} onCreated={refresh} />}
    {presentersOf && <TownHallPresentersDialog meeting={presentersOf} onClose={() => setPresentersOf(null)} />}
    {copied && <NewTownHallDialog day={now} timeZone={timeZone} from={copied} onClose={() => setCopied(null)} onCreated={refresh} />}
    {creating === "townHall" && <NewTownHallDialog day={now} timeZone={timeZone} onClose={() => setCreating(null)} onCreated={refresh} />}
  </main>;
}
