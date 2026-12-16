import { useInfiniteQuery, useMutation } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { auditApi, type AuditFilter } from "../../api/audit";

const PAGE = 100;

/**
 * The organisation's audit log (spec §10.2, T-243, docs/00 D52): filter by action prefix and dates, newest first with
 * "load more", download as CSV, and check the hash chain.
 */
export function AuditAdmin() {
  const { t, i18n } = useTranslation();
  const [draft, setDraft] = useState<AuditFilter>({});
  const [filter, setFilter] = useState<AuditFilter>({});
  const rows = useInfiniteQuery({
    queryKey: ["admin-audit", filter], initialPageParam: undefined as number | undefined,
    queryFn: ({ pageParam }) => auditApi.list(filter, pageParam),
    getNextPageParam: (last) => (last.length === PAGE ? last[last.length - 1]!.id : undefined),
  });
  const verify = useMutation({ mutationFn: auditApi.verify });
  const when = new Intl.DateTimeFormat(i18n.language, { dateStyle: "short", timeStyle: "medium" });
  // Dates are whole days in the browser's zone, sent as instants.
  const day = (value: string | undefined, end: boolean) => value ? new Date(`${value}T00:00:00`).getTime() + (end ? 86_400_000 : 0) : undefined;
  return (
    <section className="bc-admin-section" aria-label={t("admin.audit.title")}>
      <h2>{t("admin.audit.title")}</h2>
      <form className="bc-admin-filters" onSubmit={(e) => {
        e.preventDefault();
        const from = day(draft.from, false);
        const to = day(draft.to, true);
        setFilter({ action: draft.action?.trim() || undefined, keyword: draft.keyword?.trim() || undefined, from: from ? new Date(from).toISOString() : undefined, to: to ? new Date(to).toISOString() : undefined });
      }}>
        <label>{t("admin.audit.action")}<input value={draft.action ?? ""} placeholder="policy." onChange={(e) => setDraft({ ...draft, action: e.target.value })} /></label>
        <label>{t("admin.audit.keyword")}<input type="search" value={draft.keyword ?? ""} onChange={(e) => setDraft({ ...draft, keyword: e.target.value })} /></label>
        <label>{t("admin.audit.from")}<input type="date" value={draft.from ?? ""} onChange={(e) => setDraft({ ...draft, from: e.target.value })} /></label>
        <label>{t("admin.audit.to")}<input type="date" value={draft.to ?? ""} onChange={(e) => setDraft({ ...draft, to: e.target.value })} /></label>
        <button type="submit">{t("admin.audit.apply")}</button>
        <a href={auditApi.exportUrl(filter)} download="audit-log.csv">{t("admin.audit.export")}</a>
        <button type="button" onClick={() => verify.mutate()}>{t("admin.audit.verify")}</button>
      </form>
      {verify.data && <p role="status">{verify.data.valid ? t("admin.audit.chainOk", { count: verify.data.checked })
        : t("admin.audit.chainBroken", { id: verify.data.firstBrokenId })}</p>}
      <table className="bc-admin-table">
        <thead><tr><th>{t("admin.audit.time")}</th><th>{t("admin.audit.action")}</th><th>{t("admin.audit.result")}</th><th>{t("admin.audit.who")}</th>
          <th>{t("admin.audit.what")}</th></tr></thead>
        <tbody>{(rows.data?.pages ?? []).flat().map((r) => <tr key={r.id}>
          <td>{when.format(new Date(r.occurredAt))}</td><td><code>{r.action}</code></td><td>{t(r.result === 0 ? "admin.audit.success" : r.result === 1 ? "admin.audit.denied" : "admin.audit.failure")}</td>
          <td>{r.actor ?? r.userId ?? ""}</td><td>{[r.entity, r.entityId].filter(Boolean).join(" ")}</td>
        </tr>)}</tbody>
      </table>
      {rows.data?.pages[0]?.length === 0 && <p>{t("admin.audit.none")}</p>}
      {rows.hasNextPage && <button type="button" onClick={() => void rows.fetchNextPage()}>{t("admin.audit.more")}</button>}
    </section>
  );
}
