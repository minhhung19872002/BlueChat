import { useInfiniteQuery, useMutation } from "@tanstack/react-query";
import { Fragment, useState } from "react";
import { useTranslation } from "react-i18next";
import { dateFormat, fromLocalInput, readerTime } from "../../format";
import { auditApi, type AuditFilter, type AuditRow } from "../../api/audit";

const PAGE = 100;

/** A value as it is read: words as they are, anything else as JSON. */
const shown = (value: unknown) => value === undefined || value === null ? "" : typeof value === "string" ? value : JSON.stringify(value);

/** The kept JSON as its fields; a value that is no object stands alone. */
function fields(json: string | null): Record<string, unknown> {
  if (!json) return {};
  try {
    const value: unknown = JSON.parse(json);
    return value && typeof value === "object" && !Array.isArray(value) ? value as Record<string, unknown> : { "": value };
  } catch { return { "": json }; }
}

/**
 * One row in full (T-962; Microsoft Learn "Search the audit log", updated 2026-12-08, read 2026-12-25: "Select a specific activity to see more
 * details about the activity"; "The IP address of the device that was used to perform the activity."): the address, and what was written down,
 * with the value before it where there was one.
 */
function AuditDetails({ row }: { row: AuditRow }) {
  const { t } = useTranslation();
  const before = fields(row.oldValue), after = fields(row.newValue);
  const names = [...new Set([...Object.keys(before), ...Object.keys(after)])];
  const compared = row.oldValue !== null;
  return <div className="bc-audit-details">
    <p>{t("admin.audit.ip")}: {row.ip ?? t("admin.audit.ipNone")}</p>
    {names.length > 0 && <table className="bc-admin-table">
      <thead><tr><th>{t("admin.audit.field")}</th>{compared && <th>{t("admin.audit.before")}</th>}<th>{t(compared ? "admin.audit.after" : "admin.audit.value")}</th></tr></thead>
      <tbody>{names.map((name) => <tr key={name}><td><code>{name}</code></td>{compared && <td>{shown(before[name])}</td>}<td>{shown(after[name])}</td></tr>)}</tbody>
    </table>}
  </div>;
}

/**
 * The organisation's audit log (spec §10.2, T-243, docs/00 D52): filter by action prefix and dates, newest first with
 * "load more", download as CSV, and check the hash chain.
 */
export function AuditAdmin() {
  const { t, i18n } = useTranslation();
  const [draft, setDraft] = useState<AuditFilter>({});
  const [filter, setFilter] = useState<AuditFilter>({});
  const [open, setOpen] = useState<number | null>(null);
  const rows = useInfiniteQuery({
    queryKey: ["admin-audit", filter], initialPageParam: undefined as number | undefined,
    queryFn: ({ pageParam }) => auditApi.list(filter, pageParam),
    getNextPageParam: (last) => (last.length === PAGE ? last[last.length - 1]!.id : undefined),
  });
  const verify = useMutation({ mutationFn: auditApi.verify });
  const when = dateFormat(i18n.language, { dateStyle: "short", timeStyle: "medium" });
  // Dates are whole days in the browser's zone, sent as instants.
  const day = (value: string | undefined, end: boolean) => value ? readerTime(fromLocalInput(`${value}T12:00`), end ? 1 : 0, 0).getTime() : undefined;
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
          <th>{t("admin.audit.what")}</th><th>{t("admin.audit.details")}</th></tr></thead>
        <tbody>{(rows.data?.pages ?? []).flat().map((r) => <Fragment key={r.id}><tr>
          <td>{when.format(new Date(r.occurredAt))}</td><td><code>{r.action}</code></td><td>{t(r.result === 0 ? "admin.audit.success" : r.result === 1 ? "admin.audit.denied" : "admin.audit.failure")}</td>
          <td>{r.actor ?? r.userId ?? ""}</td><td>{[r.entity, r.entityId].filter(Boolean).join(" ")}</td>
          <td><button type="button" aria-expanded={open === r.id} onClick={() => setOpen(open === r.id ? null : r.id)}>{t("admin.audit.details")}</button></td>
        </tr>{open === r.id && <tr><td colSpan={6}><AuditDetails row={r} /></td></tr>}</Fragment>)}</tbody>
      </table>
      {rows.data?.pages[0]?.length === 0 && <p>{t("admin.audit.none")}</p>}
      {rows.hasNextPage && <button type="button" onClick={() => void rows.fetchNextPage()}>{t("admin.audit.more")}</button>}
    </section>
  );
}
