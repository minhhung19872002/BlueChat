import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/errors";
import { holidaysApi } from "../../api/holidays";

/**
 * The organisation's holidays (T-857): people show them as a "Holidays" calendar beside their own. A holiday is on a date, or on the
 * same day every year; at most 200.
 */
export function HolidaysAdmin({ canEdit }: { canEdit: boolean }) {
  const { t, i18n } = useTranslation();
  const queryClient = useQueryClient();
  const holidays = useQuery({ queryKey: ["holidays"], queryFn: holidaysApi.list });
  const [name, setName] = useState("");
  const [date, setDate] = useState("");
  const [yearly, setYearly] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const run = (work: Promise<unknown>) => {
    setError(null);
    return work.then(() => queryClient.invalidateQueries({ queryKey: ["holidays"] }))
      .catch((e: unknown) => { setError(e instanceof ApiError && e.title ? e.title : t("error.generic")); throw e; });
  };
  const shown = (iso: string, every: boolean) => new Intl.DateTimeFormat(i18n.language, { timeZone: "UTC", day: "numeric", month: "long",
    ...(every ? {} : { year: "numeric" }) }).format(new Date(`${iso}T00:00:00Z`));
  return <section className="bc-admin-section" aria-label={t("admin.holidays.title")}>
    <h2>{t("admin.holidays.title")}</h2>
    <p className="bc-admin-hint">{t("admin.holidays.hint")}</p>
    {error && <p role="alert">{error}</p>}
    <ul className="bc-admin-list">
      {(holidays.data ?? []).map((item) => <li key={item.id}>
        <strong>{item.name}</strong> <span>{shown(item.date, item.yearly)}{item.yearly ? ` · ${t("admin.holidays.everyYear")}` : ""}</span>
        {canEdit && <span className="bc-admin-actions">
          <button type="button" onClick={() => { if (window.confirm(t("admin.holidays.confirmDelete", { name: item.name }))) void run(holidaysApi.remove(item.id)).catch(() => undefined); }}>
            {t("admin.policies.delete")}</button>
        </span>}
      </li>)}
    </ul>
    {holidays.data?.length === 0 && <p>{t("admin.holidays.none")}</p>}
    {canEdit && <form className="bc-admin-form" aria-label={t("admin.holidays.add")} onSubmit={(event) => {
      event.preventDefault();
      void run(holidaysApi.add(name.trim(), date, yearly)).then(() => { setName(""); setDate(""); }).catch(() => undefined);
    }}>
      <label>{t("admin.holidays.name")}<input value={name} maxLength={100} onChange={(e) => setName(e.target.value)} /></label>
      <label>{t("admin.holidays.date")}<input type="date" value={date} onChange={(e) => setDate(e.target.value)} /></label>
      <label><input type="checkbox" checked={yearly} onChange={(e) => setYearly(e.target.checked)} />{t("admin.holidays.everyYear")}</label>
      <button type="submit" className="bc-primary" disabled={!name.trim() || !date}>{t("admin.holidays.add")}</button>
    </form>}
  </section>;
}
