import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { dateFormat } from "../../format";
import { api, ApiError } from "../../api/client";
import { auditApi, type AuditRow } from "../../api/audit";
import { barriersApi, RetentionLocation, SensitiveInfo } from "../../api/compliance";
import type { Person } from "../../api/types";

/**
 * Information barriers and data loss prevention at the basic level (spec §10.3, T-253, T-254, docs/00 D59): segments of
 * people, barriers between two segments, and DLP policies that block messages with card numbers, citizen IDs or keywords.
 */
export function BarriersDlpAdmin({ canEdit, canSeeMatches = false }: { canEdit: boolean; canSeeMatches?: boolean }) {
  const { t, i18n } = useTranslation();
  // Recent DLP matches (T-254): blocked messages and messages sent anyway with a reason, from the audit log.
  const matches = useQuery({ queryKey: ["admin-dlp-matches"], enabled: canSeeMatches,
    queryFn: async () => (await auditApi.list({ action: "dlp." })).filter((row) => row.action === "dlp.blocked" || row.action === "dlp.override").slice(0, 50) });
  const queryClient = useQueryClient();
  const data = useQuery({ queryKey: ["admin-barriers"], queryFn: barriersApi.list });
  const dlp = useQuery({ queryKey: ["admin-dlp"], queryFn: barriersApi.dlp });
  const [error, setError] = useState<string | null>(null);
  const [segment, setSegment] = useState<{ name: string; people: Person[] }>({ name: "", people: [] });
  const [query, setQuery] = useState("");
  const found = useQuery({ queryKey: ["admin-people", query], queryFn: () => api.people(query), enabled: query.trim().length >= 2 });
  const [pair, setPair] = useState({ a: "", b: "" });
  const [policy, setPolicy] = useState({ name: "", card: true, id: true, iban: false, keywords: "", chats: true, channels: true, allowOverride: false });
  const run = (work: Promise<unknown>) => {
    setError(null);
    return work.then(() => Promise.all([queryClient.invalidateQueries({ queryKey: ["admin-barriers"] }), queryClient.invalidateQueries({ queryKey: ["admin-dlp"] })]))
      .catch((e: unknown) => setError(e instanceof ApiError && e.title ? e.title : t("error.generic")));
  };
  const segments = data.data?.segments ?? [];
  const nameOf = (id: string) => segments.find((s) => s.id === id)?.name ?? "";
  const types = (n: number) => [n & SensitiveInfo.CreditCard ? t("admin.barriers.card") : null, n & SensitiveInfo.VnCitizenId ? t("admin.barriers.citizenId") : null,
    n & SensitiveInfo.Iban ? t("admin.barriers.iban") : null]
    .filter(Boolean).join(", ");
  return (
    <section className="bc-admin-section" aria-label={t("admin.barriers.title")}>
      <h2>{t("admin.barriers.title")}</h2>
      {error && <p role="alert">{error}</p>}
      <h3>{t("admin.barriers.segments")}</h3>
      <ul className="bc-admin-list">{segments.map((s) => <li key={s.id}><strong>{s.name}</strong>
        <span>{t("admin.barriers.people", { count: s.userIds.length })}</span>
        {canEdit && <span className="bc-admin-actions"><button type="button" onClick={() => void run(barriersApi.deleteSegment(s.id))}>{t("admin.policies.delete")}</button></span>}
      </li>)}</ul>
      {canEdit && <form className="bc-admin-form" aria-label={t("admin.barriers.newSegment")} onSubmit={(e) => {
        e.preventDefault();
        void run(barriersApi.createSegment(segment.name.trim(), segment.people.map((p) => p.userId))).then(() => setSegment({ name: "", people: [] }));
      }}>
        <label>{t("admin.policies.name")}<input value={segment.name} maxLength={200} onChange={(e) => setSegment({ ...segment, name: e.target.value })} /></label>
        <label>{t("admin.policies.people")}<input value={query} placeholder={t("admin.policies.searchPeople")} onChange={(e) => setQuery(e.target.value)} /></label>
        <ul>{(found.data ?? []).filter((p) => !segment.people.some((x) => x.userId === p.userId)).map((p) => <li key={p.userId}>
          <button type="button" onClick={() => { setSegment({ ...segment, people: [...segment.people, p] }); setQuery(""); }}>{p.displayName}</button></li>)}</ul>
        <p>{segment.people.map((p) => p.displayName).join(", ")}</p>
        <button type="submit" disabled={!segment.name.trim() || segment.people.length === 0}>{t("admin.barriers.addSegment")}</button>
      </form>}
      <h3>{t("admin.barriers.barriers")}</h3>
      <ul className="bc-admin-list">{(data.data?.barriers ?? []).map((b) => <li key={b.id}>
        <span>{t("admin.barriers.between", { a: nameOf(b.segmentA), b: nameOf(b.segmentB) })}</span>
        {canEdit && <span className="bc-admin-actions"><button type="button" onClick={() => void run(barriersApi.deleteBarrier(b.id))}>{t("admin.policies.delete")}</button></span>}
      </li>)}</ul>
      {canEdit && segments.length >= 2 && <form className="bc-admin-filters" aria-label={t("admin.barriers.newBarrier")} onSubmit={(e) => {
        e.preventDefault();
        void run(barriersApi.createBarrier(pair.a, pair.b));
      }}>
        {(["a", "b"] as const).map((k) => <label key={k}>{t(k === "a" ? "admin.barriers.segmentA" : "admin.barriers.segmentB")}
          <select value={pair[k]} onChange={(e) => setPair({ ...pair, [k]: e.target.value })}>
            <option value="" />{segments.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
          </select></label>)}
        <button type="submit" disabled={!pair.a || !pair.b || pair.a === pair.b}>{t("admin.barriers.addBarrier")}</button>
      </form>}

      <h3>{t("admin.barriers.dlp")}</h3>
      <ul className="bc-admin-list">{(dlp.data ?? []).map((p) => <li key={p.id}><strong>{p.name}</strong>
        <span>{[types(p.types), p.keywords.join(", "), p.allowOverride ? t("admin.barriers.overridable") : null].filter(Boolean).join(" · ")}</span>
        {canEdit && <span className="bc-admin-actions"><button type="button" onClick={() => void run(barriersApi.deleteDlp(p.id))}>{t("admin.policies.delete")}</button></span>}
      </li>)}</ul>
      {canEdit && <form className="bc-admin-form" aria-label={t("admin.barriers.newDlp")} onSubmit={(e) => {
        e.preventDefault();
        void run(barriersApi.createDlp({
          name: policy.name.trim(), types: (policy.card ? SensitiveInfo.CreditCard : 0) | (policy.id ? SensitiveInfo.VnCitizenId : 0) | (policy.iban ? SensitiveInfo.Iban : 0),
          keywords: policy.keywords.split(",").map((k) => k.trim()).filter(Boolean),
          locations: (policy.chats ? RetentionLocation.Chats : 0) | (policy.channels ? RetentionLocation.ChannelMessages : 0), enabled: true,
          allowOverride: policy.allowOverride,
        })).then(() => setPolicy({ ...policy, name: "", keywords: "" }));
      }}>
        <label>{t("admin.policies.name")}<input value={policy.name} maxLength={200} onChange={(e) => setPolicy({ ...policy, name: e.target.value })} /></label>
        <label><input type="checkbox" checked={policy.card} onChange={(e) => setPolicy({ ...policy, card: e.target.checked })} />{t("admin.barriers.card")}</label>
        <label><input type="checkbox" checked={policy.id} onChange={(e) => setPolicy({ ...policy, id: e.target.checked })} />{t("admin.barriers.citizenId")}</label>
        <label><input type="checkbox" checked={policy.iban} onChange={(e) => setPolicy({ ...policy, iban: e.target.checked })} />{t("admin.barriers.iban")}</label>
        <label>{t("admin.barriers.keywords")}<input value={policy.keywords} onChange={(e) => setPolicy({ ...policy, keywords: e.target.value })} /></label>
        <label><input type="checkbox" checked={policy.chats} onChange={(e) => setPolicy({ ...policy, chats: e.target.checked })} />{t("admin.compliance.chats")}</label>
        <label><input type="checkbox" checked={policy.channels} onChange={(e) => setPolicy({ ...policy, channels: e.target.checked })} />{t("admin.compliance.channels")}</label>
        <label><input type="checkbox" checked={policy.allowOverride} onChange={(e) => setPolicy({ ...policy, allowOverride: e.target.checked })} />{t("admin.barriers.allowOverride")}</label>
        <button type="submit" disabled={!policy.name.trim() || (!policy.chats && !policy.channels) || (!policy.card && !policy.id && !policy.iban && !policy.keywords.trim())}>
          {t("admin.barriers.addDlp")}</button>
      </form>}
      {canSeeMatches && <>
        <h3>{t("admin.barriers.matches")}</h3>
        {(matches.data ?? []).length === 0 ? <p>{t("admin.barriers.noMatches")}</p>
          : <ul className="bc-admin-list" aria-label={t("admin.barriers.matches")}>{matches.data!.map((row) => <DlpMatch key={row.id} row={row} locale={i18n.language} />)}</ul>}
      </>}
    </section>
  );
}

/** One DLP match: when, who, which policies, and the reason given when it was sent anyway. Never the text itself. */
function DlpMatch({ row, locale }: { row: AuditRow; locale: string }) {
  const { t } = useTranslation();
  let detail: { policies?: { Name?: string; name?: string }[]; reason?: string } = {};
  try { detail = row.newValue ? JSON.parse(row.newValue) as typeof detail : {}; } catch { detail = {}; }
  const policies = (detail.policies ?? []).map((p) => p.Name ?? p.name ?? "").filter(Boolean).join(", ");
  return <li>
    <strong>{t(row.action === "dlp.blocked" ? "admin.barriers.matchBlocked" : "admin.barriers.matchOverridden")}</strong>
    <span>{dateFormat(locale, { dateStyle: "medium", timeStyle: "short" }).format(new Date(row.occurredAt))} · {row.actor ?? row.userId ?? ""}
      {policies && ` · ${policies}`}{detail.reason && ` · ${t("admin.barriers.matchReason", { reason: detail.reason })}`}</span>
  </li>;
}
