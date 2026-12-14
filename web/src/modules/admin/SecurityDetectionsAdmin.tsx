import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import { DETECTION_KINDS, detectionsCsv, securityDetectionsApi } from "../../api/securityDetections";

const day = (date: Date) => date.toISOString().slice(0, 10);

/**
 * The security detections report (T-525; Microsoft Tech Community "What's new in Microsoft Teams | October - December 2026", read
 * 2026-12-14: "a unified view of messaging security detections", "export detailed data for further investigation and response").
 * What the protections caught over a period — blocked file types, impersonating message requests, automated meeting guests — counted
 * by kind, listed newest first and downloaded as CSV.
 */
export function SecurityDetectionsAdmin() {
  const { t, i18n } = useTranslation();
  const [kind, setKind] = useState<number | null>(null);
  const [from, setFrom] = useState(() => day(new Date(Date.now() - 30 * 86_400_000)));
  const [to, setTo] = useState(() => day(new Date()));
  // The end day is included: the period runs to the start of the next day.
  const end = to ? day(new Date(new Date(`${to}T00:00:00Z`).getTime() + 86_400_000)) : "";
  const list = useQuery({ queryKey: ["admin", "security-detections", kind, from, end], queryFn: () => securityDetectionsApi.list(kind, from, end) });
  const when = new Intl.DateTimeFormat(i18n.language, { dateStyle: "short", timeStyle: "short" });
  const kindName = (value: number) => t(`admin.detections.kinds.${DETECTION_KINDS[value] ?? "blockedFile"}`);
  const download = () => {
    const url = URL.createObjectURL(new Blob([detectionsCsv(list.data?.items ?? [], kindName)], { type: "text/csv;charset=utf-8" }));
    const a = document.createElement("a");
    a.href = url;
    a.download = `security-detections-${from}-${to}.csv`;
    a.click();
    URL.revokeObjectURL(url);
  };
  return <section className="bc-admin-section" aria-label={t("admin.detections.title")}>
    <h2>{t("admin.detections.title")}</h2>
    <p>{t("admin.detections.intro")}</p>
    <div className="bc-admin-filters">
      <label>{t("admin.detections.kind")}<select value={kind ?? "all"} onChange={(event) => setKind(event.target.value === "all" ? null : Number(event.target.value))}>
        <option value="all">{t("admin.detections.allKinds")}</option>
        {DETECTION_KINDS.map((name, index) => <option key={name} value={index}>{t(`admin.detections.kinds.${name}`)}</option>)}
      </select></label>
      <label>{t("admin.detections.from")}<input type="date" value={from} max={to} onChange={(event) => setFrom(event.target.value)} /></label>
      <label>{t("admin.detections.to")}<input type="date" value={to} min={from} onChange={(event) => setTo(event.target.value)} /></label>
      <button type="button" disabled={(list.data?.items.length ?? 0) === 0} onClick={download}>{t("admin.detections.download")}</button>
    </div>
    {list.data && <ul className="bc-admin-counts" aria-label={t("admin.detections.counts")}>
      {list.data.counts.map((count) => <li key={count.kind}><strong>{count.count}</strong> {kindName(count.kind)}</li>)}
    </ul>}
    {list.isLoading ? <p>{t("app.loading")}</p> : (list.data?.items ?? []).length === 0 ? <p>{t("admin.detections.none")}</p>
      : <table className="bc-admin-table">
        <thead><tr><th>{t("admin.detections.time")}</th><th>{t("admin.detections.kind")}</th><th>{t("admin.detections.person")}</th>
          <th>{t("admin.detections.subject")}</th><th>{t("admin.detections.detail")}</th></tr></thead>
        <tbody>{list.data!.items.map((item) => <tr key={item.id}>
          <td>{when.format(new Date(item.at))}</td><td>{kindName(item.kind)}</td><td>{item.userName ?? ""}</td><td>{item.subject}</td><td>{item.detail ?? ""}</td>
        </tr>)}</tbody>
      </table>}
    {list.data?.truncated && <p>{t("admin.detections.truncated")}</p>}
    {list.error && <p role="alert">{list.error instanceof ApiError ? list.error.title : t("people.failed")}</p>}
  </section>;
}
