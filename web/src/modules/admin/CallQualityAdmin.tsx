import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { dateFormat } from "../../format";
import { reportsApi } from "../../api/reports";
import { useSession } from "../../store/session";

const DAY = 86_400_000;
const pct = (v: number | null) => (v === null ? "—" : `${Math.round(v * 1000) / 10} %`);
const ms = (v: number | null) => (v === null ? "—" : `${Math.round(v)} ms`);
const NETWORKS = ["wired", "wifi", "mobile", "vpn"];
const networkLabel = (network: string) => `admin.quality.networkKind.${NETWORKS.includes(network) ? network : "unknown"}`;
/** Freezes and their total time, e.g. "3 × 2.3 s"; a dash when the browser did not count. */
const frozen = (count: number | null, totalMs: number | null) => (count === null ? "—" : count === 0 ? "0" : `${count} × ${Math.round((totalMs ?? 0) / 100) / 10} s`);
const judged = (quality: number) => (quality === 0 ? "admin.quality.good" : quality === 1 ? "admin.quality.poor" : "admin.quality.unclassified");

/**
 * Call quality for admins (spec §10.2, T-242, docs/00 D53): over a period, how many minutes of calls were poor by
 * Microsoft's audio thresholds (video apart, by frames lost), by connection type, and the calls with the most poor minutes, each opening its per-person minutes.
 */
export function CallQualityAdmin() {
  const { t, i18n } = useTranslation();
  const [days, setDays] = useState(7);
  // The period ends at the start of the next minute, so the query key stays the same while the page is open.
  const [to] = useState(() => new Date(Math.ceil(Date.now() / 60_000) * 60_000));
  const from = new Date(to.getTime() - days * DAY);
  const summary = useQuery({ queryKey: ["admin-call-quality", days], queryFn: () => reportsApi.callQuality(from.toISOString(), to.toISOString()) });
  const [call, setCall] = useState<string | null>(null);
  const when = dateFormat(i18n.language, { dateStyle: "short", timeStyle: "short" });
  // A week is named by its Monday, a UTC date (the server groups in UTC).
  const week = new Intl.DateTimeFormat(i18n.language, { dateStyle: "medium", timeZone: "UTC" });
  const s = summary.data;
  return (
    <section className="bc-admin-section" aria-label={t("admin.quality.title")}>
      <h2>{t("admin.quality.title")}</h2>
      <p>{t("admin.quality.intro")}</p>
      <label>{t("admin.quality.period")}
        <select value={days} onChange={(e) => { setDays(Number(e.target.value)); setCall(null); }}>
          {[1, 7, 30, 90].map((d) => <option key={d} value={d}>{t("admin.quality.days", { count: d })}</option>)}
        </select>
      </label>
      {s && <>
        <p role="status">{t("admin.quality.totals", { calls: s.totals.calls, reports: s.totals.reports, poor: s.totals.poor, share: pct(s.totals.poorShare),
          unclassified: s.totals.unclassified })}</p>
        {(s.totals.videoClassified ?? 0) > 0 && <p>{t("admin.quality.videoTotals", { poor: s.totals.videoPoor ?? 0, judged: s.totals.videoClassified ?? 0,
          share: pct(s.totals.videoPoorShare ?? 0) })}</p>}
        {(s.byWeek ?? []).length > 0 && <table className="bc-admin-table">
          <caption>{t("admin.quality.byWeek")}</caption>
          <thead><tr><th>{t("admin.quality.week")}</th><th>{t("admin.quality.calls")}</th><th>{t("admin.quality.minutes")}</th>
            <th>{t("admin.quality.poorShare")}</th><th>{t("admin.quality.videoPoorMinutes")}</th></tr></thead>
          <tbody>{(s.byWeek ?? []).map((w) => <tr key={w.weekStart}><td>{week.format(new Date(w.weekStart))}</td><td>{w.calls}</td><td>{w.reports}</td>
            <td>{pct(w.poorShare)}</td><td>{w.videoPoor}</td></tr>)}</tbody>
        </table>}
        {(s.byNetwork ?? []).length > 0 && <table className="bc-admin-table">
          <caption>{t("admin.quality.byNetwork")}</caption>
          <thead><tr><th>{t("admin.quality.network")}</th><th>{t("admin.quality.minutes")}</th><th>{t("admin.quality.poorShare")}</th></tr></thead>
          <tbody>{(s.byNetwork ?? []).map((n) => <tr key={n.network}><td>{t(networkLabel(n.network))}</td><td>{n.reports}</td><td>{pct(n.poorShare)}</td></tr>)}</tbody>
        </table>}
        {s.ratings && s.ratings.rated > 0 && <table className="bc-admin-table">
          <caption>{t("admin.quality.ratings", { rated: s.ratings.rated, poor: pct(s.ratings.poorShare) })}</caption>
          <thead><tr><th>{t("admin.quality.ratedBy")}</th><th>{t("admin.quality.rating")}</th><th>{t("admin.quality.feedback")}</th></tr></thead>
          <tbody>{s.ratings.comments.map((c) => <tr key={`${c.callId}-${c.userId}`}><td>{c.displayName}</td>
            <td>{c.rating >= 3 ? t("call.surveyGood") : t("call.surveyPoor")}</td><td>{c.comment}</td></tr>)}</tbody>
        </table>}
        {(s.byBuilding ?? []).some((b) => b.building !== null) && <table className="bc-admin-table">
          <caption>{t("admin.quality.byBuilding")}</caption>
          <thead><tr><th>{t("admin.quality.building")}</th><th>{t("admin.quality.minutes")}</th><th>{t("admin.quality.poorShare")}</th></tr></thead>
          <tbody>{(s.byBuilding ?? []).map((b) => <tr key={b.building ?? ""}><td>{b.building ?? t("admin.quality.noBuilding")}</td><td>{b.reports}</td>
            <td>{pct(b.poorShare)}</td></tr>)}</tbody>
        </table>}
        {s.byConnection.length > 0 && <table className="bc-admin-table">
          <caption>{t("admin.quality.byConnection")}</caption>
          <thead><tr><th>{t("admin.quality.connection")}</th><th>{t("admin.quality.minutes")}</th><th>{t("admin.quality.poorShare")}</th></tr></thead>
          <tbody>{s.byConnection.map((c) => <tr key={c.connection}><td>{c.connection}</td><td>{c.reports}</td><td>{pct(c.poorShare)}</td></tr>)}</tbody>
        </table>}
        {s.worstCalls.length === 0 ? <p>{t("admin.quality.noPoor")}</p> : <table className="bc-admin-table">
          <caption>{t("admin.quality.worst")}</caption>
          <thead><tr><th>{t("admin.quality.started")}</th><th>{t("admin.quality.people")}</th><th>{t("admin.quality.poorMinutes")}</th>
            <th>{t("admin.quality.videoPoorMinutes")}</th><th>{t("admin.quality.frozen")}</th><th>{t("admin.quality.rtt")}</th><th>{t("admin.quality.loss")}</th>
            <th>{t("admin.quality.jitter")}</th><th /></tr></thead>
          <tbody>{s.worstCalls.map((c) => <tr key={c.callId}>
            <td>{when.format(new Date(c.startedAt))}</td><td>{c.people}</td><td>{c.poor} / {c.reports}</td><td>{c.videoPoor ?? 0}</td><td>{frozen(c.videoFreezes ?? null, c.videoFreezeMs ?? null)}</td><td>{ms(c.rttMsMax)}</td><td>{pct(c.lossMax)}</td>
            <td>{ms(c.jitterMsMax)}</td>
            <td><button type="button" aria-expanded={call === c.callId} onClick={() => setCall(call === c.callId ? null : c.callId)}>{t("admin.quality.details")}</button></td>
          </tr>)}</tbody>
        </table>}
      </>}
      {call && <CallMinutes call={call} />}
      <BuildingData />
    </section>
  );
}

/** What each person's browser said of a call, minute by minute. */
export function CallMinutes({ call }: { call: string }) {
  const { t, i18n } = useTranslation();
  const detail = useQuery({ queryKey: ["admin-call-quality-call", call], queryFn: () => reportsApi.callQualityOfCall(call) });
  const when = dateFormat(i18n.language, { dateStyle: "short", timeStyle: "short" });
  if (!detail.data) return null;
  return <table className="bc-admin-table">
    <caption>{t("admin.quality.perMinute")}</caption>
    <thead><tr><th>{t("admin.quality.person")}</th><th>{t("admin.quality.time")}</th><th>{t("admin.quality.result")}</th><th>{t("admin.quality.rtt")}</th>
      <th>{t("admin.quality.loss")}</th><th>{t("admin.quality.jitter")}</th><th title={t("admin.quality.atNodeHint")}>{t("admin.quality.atNode")}</th><th>{t("admin.quality.connection")}</th><th>{t("admin.quality.network")}</th><th>{t("admin.quality.building")}</th><th>{t("admin.quality.video")}</th>
      <th>{t("admin.quality.frameLoss")}</th><th>{t("admin.quality.frozen")}</th></tr></thead>
    <tbody>{detail.data.map((r, i) => <tr key={i}>
      <td>{r.displayName}</td><td>{when.format(new Date(r.from))}</td>
      <td>{t(judged(r.quality))}</td>
      <td>{ms(r.rttMsAvg)}</td><td>{pct(Math.max(r.lossUpAvg ?? 0, r.lossDownAvg ?? 0))}</td><td>{ms(r.jitterMsAvg)}</td>
      <td>{r.nodeLossUpAvg == null ? "—" : `${pct(r.nodeLossUpAvg)} · ${ms(r.nodeJitterUpMsAvg ?? null)}`}</td><td>{r.connection ?? "—"}</td><td>{t(networkLabel(r.network ?? "unknown"))}</td><td>{r.building ?? "—"}</td>
      <td>{t(judged(r.videoQuality ?? 2))}</td><td>{pct(r.videoFrameLossAvg ?? null)}</td><td>{frozen(r.videoFreezes ?? null, r.videoFreezeMs ?? null)}</td>
    </tr>)}</tbody>
  </table>;
}

/**
 * The tenant's networks and buildings (docs/00 D53), so minutes read by building: a file in the layout Microsoft's call quality
 * dashboard takes (no header, comma or TAB separated). Seen with reports.view; replaced with tenant.edit.
 */
function BuildingData() {
  const { t } = useTranslation();
  const canUpload = useSession((s) => s.me?.permissions.includes("chat.admin.tenant.edit") ?? false);
  const queryClient = useQueryClient();
  const sites = useQuery({ queryKey: ["admin-building-data"], queryFn: reportsApi.buildingData });
  const upload = useMutation({
    mutationFn: async (file: File) => reportsApi.uploadBuildingData(await file.text()),
    onSuccess: (r) => { if (r.problems.length === 0) void queryClient.invalidateQueries({ queryKey: ["admin-building-data"] }); },
  });
  const buildings = new Set((sites.data ?? []).map((s) => s.buildingName)).size;
  const result = upload.data;
  return (
    <div className="bc-admin-building-data">
      <h3>{t("admin.quality.buildingData")}</h3>
      <p>{t("admin.quality.buildingDataIntro")}</p>
      {sites.data && <p>{t("admin.quality.buildingDataCount", { networks: sites.data.length, buildings })}</p>}
      {canUpload && <label>{t("admin.quality.buildingDataUpload")}
        <input type="file" accept=".csv,.tsv,.txt,text/csv,text/tab-separated-values" onChange={(e) => {
          const file = e.target.files?.[0];
          if (file) upload.mutate(file);
          e.target.value = "";
        }} />
      </label>}
      {result && (result.problems.length === 0
        ? <p role="status">{t("admin.quality.buildingDataStored", { count: result.networks })}</p>
        : <div role="alert"><p>{t("admin.quality.buildingDataRejected")}</p>
          <ul>{result.problems.map((p) => <li key={`${p.line}-${p.problem}`}>
            {t(`admin.quality.problem.${p.problem}`, { line: p.line, other: p.otherLine ?? "" })}</li>)}</ul></div>)}
    </div>
  );
}
