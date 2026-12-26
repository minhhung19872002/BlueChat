import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { dateFormat } from "../../format";
import { reportsApi } from "../../api/reports";
import { TrendChart } from "./TrendChart";

const COUNTS = ["activeUsers", "activeGuests", "activeExternal", "activeChannels", "activeSharedChannels", "meetings", "posts", "replies", "mentions", "reactions",
  "urgentMessages"] as const;
/** What the trend may show (T-929), with the words of the table's columns where they are the same. */
const TRENDS = ["activeTeams", "activePeople", "posts", "replies", "reactions"] as const;
const PRIVACY = ["public", "private", "orgWide"] as const;

/** How each team was used over the last 7, 30, 90 or 180 days, and the CSV (T-905). */
export function TeamUsageAdmin() {
  const { t, i18n } = useTranslation();
  const [days, setDays] = useState(30);
  const [find, setFind] = useState("");
  const [trend, setTrend] = useState<(typeof TRENDS)[number]>("activeTeams");
  const [team, setTeam] = useState("");
  const report = useQuery({ queryKey: ["admin-team-usage", days], queryFn: () => reportsApi.teamUsage(days) });
  const own = useQuery({ queryKey: ["admin-team-usage-trend", team, days], queryFn: () => reportsApi.teamUsageTrend(team, days), enabled: team !== "" });
  // One team is either active or not: its people say more (T-933).
  const measures = team ? TRENDS.filter((x) => x !== "activeTeams") : TRENDS;
  const shown = team && trend === "activeTeams" ? "activePeople" : trend;
  const when = dateFormat(i18n.language, { dateStyle: "short", timeStyle: "short" });
  const wanted = find.trim().toLocaleLowerCase();
  const r = report.data;
  return (
    <section className="bc-admin-section" aria-label={t("admin.teamUsage.title")}>
      <h2>{t("admin.teamUsage.title")}</h2>
      <div className="bc-admin-filters">
        <label>{t("admin.quality.period")}
          <select value={days} onChange={(e) => setDays(Number(e.target.value))}>
            {[7, 30, 90, 180].map((d) => <option key={d} value={d}>{t("admin.quality.days", { count: d })}</option>)}
          </select>
        </label>
        <label>{t("admin.teamUsage.find")} <input type="search" value={find} onChange={(e) => setFind(e.target.value)} /></label>
        <a href={reportsApi.teamUsageCsvUrl(days)} download="team-usage.csv">{t("admin.audit.export")}</a>
      </div>
      {report.isError && <p role="alert">{t("admin.teamUsage.failed")}</p>}
      {r && <>
        <p role="status">{t("admin.teamUsage.totals", { active: r.activeTeams, teams: r.teams.length })}</p>
        {r.trend && <>
          <label className="bc-trend-choice">{t("admin.trend.of")}
            <select value={team} onChange={(e) => setTeam(e.target.value)}>
              <option value="">{t("admin.trend.allTeams")}</option>
              {[...r.teams].sort((a, b) => a.name.localeCompare(b.name, i18n.language)).map((x) => <option key={x.teamId} value={x.teamId}>{x.name}</option>)}
            </select>
          </label>
          <label className="bc-trend-choice">{t("admin.trend.show")}
            <select value={shown} onChange={(e) => setTrend(e.target.value as typeof trend)}>
              {measures.map((x) => <option key={x} value={x}>{t(`admin.teamUsage.${x}`)}</option>)}
            </select>
          </label>
          {team && own.isError ? <p role="alert">{t("admin.teamUsage.failed")}</p>
            : (!team || own.data) && <TrendChart label={t(`admin.teamUsage.${shown}`)} points={(team ? own.data! : r.trend).map((d) => ({ day: d.day, value: d[shown] }))} />}
        </>}
        <div style={{ overflowX: "auto" }}>
          <table className="bc-admin-table">
            <thead><tr><th>{t("admin.teamUsage.team")}</th><th>{t("admin.teamUsage.privacy")}</th><th>{t("admin.usage.last")}</th>
              {COUNTS.map((c) => <th key={c}>{t(`admin.teamUsage.${c}`)}</th>)}</tr></thead>
            <tbody>{r.teams.filter((x) => x.name.toLocaleLowerCase().includes(wanted)).map((x) => <tr key={x.teamId}>
              <td>{x.name}</td><td>{t(`admin.teamUsage.${PRIVACY[x.visibility] ?? "private"}`)}</td>
              <td>{x.lastActivity ? when.format(new Date(x.lastActivity)) : t("admin.usage.never")}</td>
              {COUNTS.map((c) => <td key={c}>{x[c]}</td>)}
            </tr>)}</tbody>
          </table>
        </div>
      </>}
    </section>
  );
}
