import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { dateFormat } from "../../format";
import { reportsApi } from "../../api/reports";

const DAY = 86_400_000;
/** The kinds of client of the device usage columns (T-241). */
const PLATFORMS = ["windows", "web", "android", "ios"] as const;

/** Usage of BlueChat over a period (spec §10.2, T-241, docs/00 D54): totals, each person's activity, and the CSV. */
export function UsageAdmin() {
  const { t, i18n } = useTranslation();
  const [days, setDays] = useState(30);
  const [to] = useState(() => new Date(Math.ceil(Date.now() / 60_000) * 60_000));
  const from = new Date(to.getTime() - days * DAY).toISOString();
  const report = useQuery({ queryKey: ["admin-usage", days], queryFn: () => reportsApi.usage(from, to.toISOString()) });
  const when = dateFormat(i18n.language, { dateStyle: "short", timeStyle: "short" });
  const r = report.data;
  return (
    <section className="bc-admin-section" aria-label={t("admin.usage.title")}>
      <h2>{t("admin.usage.title")}</h2>
      <div className="bc-admin-filters">
        <label>{t("admin.quality.period")}
          <select value={days} onChange={(e) => setDays(Number(e.target.value))}>
            {[7, 30, 90].map((d) => <option key={d} value={d}>{t("admin.quality.days", { count: d })}</option>)}
          </select>
        </label>
        <a href={reportsApi.usageCsvUrl(from, to.toISOString())} download="usage.csv">{t("admin.audit.export")}</a>
      </div>
      {r && <>
        <p role="status">{t("admin.usage.totals", { active: r.activeUsers, people: r.people.length, chat: r.chatMessages, channel: r.channelMessages,
          calls: r.callsJoined, minutes: r.callMinutes })}</p>
        <p>{t("admin.usage.devices")}: {PLATFORMS.map((p) => `${t(`admin.usage.platform.${p}`)} ${r.platformUsers?.[p] ?? 0}`).join(" · ")}</p>
        <table className="bc-admin-table">
          <thead><tr><th>{t("admin.usage.person")}</th><th>{t("admin.usage.last")}</th><th>{t("admin.usage.chat")}</th><th>{t("admin.usage.channel")}</th>
            <th>{t("admin.usage.calls")}</th><th>{t("admin.usage.organized")}</th><th>{t("admin.usage.attended")}</th><th>{t("admin.usage.minutes")}</th>
            {PLATFORMS.map((p) => <th key={p}>{t(`admin.usage.platform.${p}`)}</th>)}</tr></thead>
          <tbody>{r.people.map((p) => <tr key={p.userId}>
            <td>{p.displayName}</td><td>{p.lastActivity ? when.format(new Date(p.lastActivity)) : t("admin.usage.never")}</td><td>{p.chatMessages}</td>
            <td>{p.channelMessages}</td><td>{p.callsJoined}</td><td>{p.meetingsOrganized}</td><td>{p.meetingsAttended}</td><td>{p.callMinutes}</td>
            {PLATFORMS.map((k) => <td key={k}>{p.platforms?.includes(k) ? <span aria-label={t("admin.usage.used")}>✓</span> : ""}</td>)}
          </tr>)}</tbody>
        </table>
      </>}
    </section>
  );
}
