import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { webinarsApi, type SitePresenter } from "../../api/webinars";

/**
 * Presenters on the event site (T-865): the first six not hidden appear on the page; "To top", "To bottom" and "Hide from attendees" /
 * "Show to attendees" save at once.
 */
export function SitePresenters({ meetingId }: { meetingId: string }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const key = ["webinar-site-presenters", meetingId];
  const list = useQuery({ queryKey: key, queryFn: () => webinarsApi.sitePresenters(meetingId) });
  const [error, setError] = useState<string | null>(null);
  const people = list.data ?? [];
  if (people.length === 0) return null;
  const save = (next: SitePresenter[]) => {
    setError(null);
    queryClient.setQueryData(key, next);
    void webinarsApi.saveSitePresenters(meetingId, next.map((p) => p.id), next.filter((p) => p.hidden).map((p) => p.id))
      .then((saved) => queryClient.setQueryData(key, saved))
      .catch((e: unknown) => { setError(e instanceof Error && e.message ? e.message : t("webinar.presenterFailed")); void list.refetch(); });
  };
  let shown = 0;
  return <fieldset className="bc-webinar-presenters">
    <legend>{t("webinar.sitePresenters")}</legend>
    <p className="bc-meeting-hint">{t("webinar.sitePresentersHint")}</p>
    <ol>{people.map((p, i) => {
      const onSite = !p.hidden && shown++ < 6;
      return <li key={p.id} aria-label={p.name}>
        <span>{p.name}{p.external && <em> · {t("webinar.externalShort")}</em>}
          {" · "}<em>{p.hidden ? t("webinar.hiddenFromAttendees") : onSite ? t("webinar.onSite") : t("webinar.notOnSite")}</em></span>
        <button type="button" disabled={i === 0} onClick={() => save([p, ...people.filter((x) => x.id !== p.id)])}>{t("webinar.toTop")}</button>
        <button type="button" disabled={i === people.length - 1} onClick={() => save([...people.filter((x) => x.id !== p.id), p])}>{t("webinar.toBottom")}</button>
        <button type="button" onClick={() => save(people.map((x) => (x.id === p.id ? { ...x, hidden: !x.hidden } : x)))}>
          {p.hidden ? t("webinar.showToAttendees") : t("webinar.hideFromAttendees")}</button>
      </li>;
    })}</ol>
    {error && <p role="alert">{error}</p>}
  </fieldset>;
}
