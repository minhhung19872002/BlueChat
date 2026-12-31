import { useInfiniteQuery, useQuery } from "@tanstack/react-query";
import { Fragment, useState } from "react";
import { useTranslation } from "react-i18next";
import { reportsApi, type MonitoredCall, type MonitoredFilter } from "../../api/reports";
import type { Person } from "../../api/types";
import { dateFormat } from "../../format";
import { CallMinutes } from "./CallQualityAdmin";
import { PersonSearch } from "./PoliciesAdmin";

/** What makes a minute poor, in the order the advice is given. */
const CAUSES = ["delay", "loss", "jitter", "video"] as const;
const HALF_MINUTE = 30_000;

/** Meetings and calls across the organisation (T-1039): those going on, those of the last 30 days, who was in one and what went wrong for them. */
export function CallMonitorAdmin() {
  const { t, i18n } = useTranslation();
  const [now, setNow] = useState(true);
  const [person, setPerson] = useState<Person | null>(null);
  const [issue, setIssue] = useState("");
  const [kind, setKind] = useState("");
  const [meetingId, setMeetingId] = useState("");
  const [day, setDay] = useState("");
  const [open, setOpen] = useState<string | null>(null);
  // Half a meeting ID finds nothing: it narrows the list once its 12 digits are there.
  const code = meetingId.replace(/\D/g, "");
  const filter: MonitoredFilter = { ...(person && { userId: person.userId }), ...(issue && { issue }), ...(kind && { kind }), ...(code.length === 12 && { meetingId: code }) };
  if (day && !now) {
    const start = new Date(`${day}T00:00:00`);
    const end = new Date(start);
    end.setDate(end.getDate() + 1);
    Object.assign(filter, { from: start.toISOString(), to: end.toISOString() });
  }
  const list = useInfiniteQuery({
    queryKey: ["admin-calls", now, filter], queryFn: ({ pageParam }) => reportsApi.calls(now, filter, pageParam),
    initialPageParam: undefined as string | undefined, getNextPageParam: (last) => last.next ?? undefined, refetchInterval: now ? HALF_MINUTE : false,
  });
  const calls = list.data?.pages.flatMap((page) => page.calls) ?? [];
  const when = dateFormat(i18n.language, { dateStyle: "short", timeStyle: "short" });
  const part = new Intl.NumberFormat(i18n.language, { style: "percent", maximumFractionDigits: 1 });
  const name = (call: MonitoredCall) => t(call.meeting ? "admin.monitor.meeting" : "admin.monitor.call");
  return (
    <section className="bc-admin-section" aria-label={t("admin.monitor.title")}>
      <h2>{t("admin.monitor.title")}</h2>
      <p>{t("admin.monitor.intro")}</p>
      <div className="bc-admin-filters">
        <label>{t("admin.monitor.which")}
          <select value={now ? "now" : "done"} onChange={(e) => { setNow(e.target.value === "now"); setOpen(null); }}>
            <option value="now">{t("admin.monitor.inProgress")}</option>
            <option value="done">{t("admin.monitor.completed")}</option>
          </select></label>
        <label>{t("admin.monitor.kind")}
          <select value={kind} onChange={(e) => setKind(e.target.value)}>
            <option value="">{t("admin.monitor.allKinds")}</option>
            <option value="meeting">{t("admin.monitor.meeting")}</option>
            <option value="call">{t("admin.monitor.call")}</option>
          </select></label>
        <label>{t("admin.monitor.issue")}
          <select value={issue} onChange={(e) => setIssue(e.target.value)}>
            <option value="">{t("admin.monitor.anyCall")}</option>
            {["any", "audio", "video"].map((x) => <option key={x} value={x}>{t(`admin.monitor.issues.${x}`)}</option>)}
          </select></label>
        <label>{t("admin.monitor.meetingId")} <input inputMode="numeric" value={meetingId} maxLength={20} onChange={(e) => setMeetingId(e.target.value)} /></label>
        {!now && <label>{t("admin.monitor.day")} <input type="date" value={day} onChange={(e) => setDay(e.target.value)} /></label>}
        {!now && <a href={reportsApi.callsCsvUrl(filter)} download="calls.csv">{t("admin.audit.export")}</a>}
      </div>
      {person
        ? <p>{t("admin.monitor.person")}: <strong>{person.displayName}</strong>{" "}
          <button type="button" aria-label={t("admin.monitor.clearPerson", { name: person.displayName })} onClick={() => setPerson(null)}>×</button></p>
        : <div className="bc-admin-filters"><PersonSearch label={t("admin.monitor.person")} onPick={setPerson} /></div>}
      {(list.data?.pages[0]?.shares ?? []).map((s) => <p key={s.days}>{t("admin.monitor.share", { days: s.days, calls: s.calls, issues: s.withIssues,
        part: part.format(s.calls === 0 ? 0 : s.withIssues / s.calls) })}</p>)}
      {list.isError && <p role="alert">{t("admin.monitor.failed")}</p>}
      {list.data && calls.length === 0 && <p role="status">{t(now ? "admin.monitor.noneNow" : "admin.monitor.none")}</p>}
      {calls.length > 0 && <div style={{ overflowX: "auto" }}>
        <table className="bc-admin-table">
          <caption>{t(now ? "admin.monitor.inProgress" : "admin.monitor.completed")}</caption>
          <thead><tr><th>{t("admin.quality.started")}</th>{!now && <th>{t("admin.monitor.ended")}</th>}<th>{t("admin.monitor.kind")}</th><th>{t("admin.monitor.meetingId")}</th>
            <th>{t(now ? "admin.monitor.peopleNow" : "admin.quality.people")}</th><th>{t("admin.monitor.audioPoor")}</th><th>{t("admin.monitor.videoPoor")}</th><th /></tr></thead>
          <tbody>{calls.map((c) => <Fragment key={c.callId}>
            <tr><td>{when.format(new Date(c.startedAt))}</td>{!now && <td>{c.endedAt ? when.format(new Date(c.endedAt)) : "—"}</td>}<td>{name(c)}</td>
              <td className="bc-admin-code">{c.meetingId ? c.meetingId.replace(/(\d{3})(?=\d)/g, "$1 ") : "—"}</td><td>{c.people}</td><td>{c.audioPoorMinutes}</td><td>{c.videoPoorMinutes}</td>
              <td><button type="button" aria-expanded={open === c.callId} aria-label={t("admin.monitor.open", { kind: name(c).toLocaleLowerCase(i18n.language), time: when.format(new Date(c.startedAt)) })}
                onClick={() => setOpen(open === c.callId ? null : c.callId)}>{t("admin.monitor.details")}</button></td></tr>
            {open === c.callId && <tr><td colSpan={now ? 7 : 8}><div className="bc-admin-call-detail"><CallDetail call={c.callId} live={now} /></div></td></tr>}
          </Fragment>)}</tbody>
        </table>
      </div>}
      {list.hasNextPage && <button type="button" disabled={list.isFetchingNextPage} onClick={() => void list.fetchNextPage()}>{t("admin.monitor.more")}</button>}
    </section>
  );
}

/** Who was in one call and when, what went wrong for each, what to try, and the minutes themselves. */
function CallDetail({ call, live }: { call: string; live: boolean }) {
  const { t, i18n } = useTranslation();
  const detail = useQuery({ queryKey: ["admin-call", call], queryFn: () => reportsApi.call(call), refetchInterval: live ? HALF_MINUTE : false });
  const time = dateFormat(i18n.language, { timeStyle: "short" });
  if (detail.isError) return <p role="alert">{t("admin.monitor.detailFailed")}</p>;
  if (!detail.data) return null;
  const people = detail.data.people;
  const seen = CAUSES.filter((cause) => people.some((p) => p.causes[cause]));
  return <>
    <table className="bc-admin-table">
      <caption>{t("admin.monitor.peopleIn")}</caption>
      <thead><tr><th>{t("admin.quality.person")}</th><th>{t("admin.monitor.times")}</th><th>{t("admin.monitor.trouble")}</th></tr></thead>
      <tbody>{people.map((p) => <tr key={p.userId}>
        <td>{p.displayName}{p.guest && ` (${t("admin.monitor.guest")})`}</td>
        <td>{p.stretches.map((s) => `${time.format(new Date(s.joinedAt))} – ${s.leftAt ? time.format(new Date(s.leftAt)) : t("admin.monitor.stillIn")}`).join(", ")}</td>
        <td>{p.minutes === 0 ? t("admin.monitor.unmeasured") : CAUSES.filter((cause) => p.causes[cause])
          .map((cause) => t("admin.monitor.causeMinutes", { cause: t(`admin.monitor.cause.${cause}`), count: p.causes[cause] })).join(", ") || t("admin.monitor.fine")}</td>
      </tr>)}</tbody>
    </table>
    {seen.length > 0 && <><h3>{t("admin.monitor.advice")}</h3><ul>{seen.map((cause) => <li key={cause}>{t(`admin.monitor.adviceFor.${cause}`)}</li>)}</ul></>}
    {people.some((p) => p.minutes > 0) && <div style={{ overflowX: "auto" }}><CallMinutes call={call} /></div>}
  </>;
}
