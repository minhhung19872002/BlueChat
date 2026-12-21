import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { webinarsApi, type ExternalPresenter } from "../../api/webinars";

/**
 * External presenters (T-864): up to 20 people from outside the organisation, each mailed their own link that makes them a presenter past the
 * lobby; "Copy" the link, "Reload" for a new one (the old stops working), or take them off.
 */
export function ExternalPresenters({ meetingId }: { meetingId: string }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const key = ["webinar-presenters", meetingId];
  const list = useQuery({ queryKey: key, queryFn: () => webinarsApi.externalPresenters(meetingId) });
  const [name, setName] = useState("");
  const [email, setEmail] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [copied, setCopied] = useState<string | null>(null);
  const fail = (e: unknown) => setError(e instanceof Error && e.message ? e.message : t("webinar.presenterFailed"));
  const replace = (saved: ExternalPresenter) =>
    queryClient.setQueryData<ExternalPresenter[]>(key, (old) => (old ?? []).map((p) => (p.id === saved.id ? saved : p)));
  const people = list.data ?? [];
  const full = people.length >= 20;
  const add = () => {
    if (!name.trim() || !email.trim() || full) return;
    setError(null);
    void webinarsApi.addExternalPresenter(meetingId, name.trim(), email.trim())
      .then((saved) => { queryClient.setQueryData<ExternalPresenter[]>(key, (old) => [...(old ?? []), saved]); setName(""); setEmail(""); })
      .catch(fail);
  };
  return <fieldset className="bc-webinar-presenters">
    <legend>{t("webinar.externalPresenters")}</legend>
    <p className="bc-meeting-hint">{t("webinar.externalPresentersHint")}</p>
    {people.length > 0 && <ul>{people.map((p) => <li key={p.id}>
      <span>{p.name} <em>{p.email}</em></span>
      {p.link && <button type="button" onClick={() => {
        void navigator.clipboard.writeText(p.link!).then(() => setCopied(p.id)).catch(fail);
      }}>{copied === p.id ? t("webinar.linkCopied") : t("webinar.copyLink")}</button>}
      <button type="button" title={t("webinar.reloadLinkHint")} onClick={() => {
        setError(null); setCopied(null);
        void webinarsApi.renewExternalPresenterLink(meetingId, p.id).then(replace).catch(fail);
      }}>{t("webinar.reloadLink")}</button>
      <button type="button" onClick={() => {
        if (!window.confirm(t("webinar.removePresenterConfirm", { name: p.name }))) return;
        setError(null);
        void webinarsApi.removeExternalPresenter(meetingId, p.id)
          .then(() => queryClient.setQueryData<ExternalPresenter[]>(key, (old) => (old ?? []).filter((x) => x.id !== p.id))).catch(fail);
      }}>{t("webinar.removePresenter")}</button>
    </li>)}</ul>}
    {full ? <p className="bc-meeting-hint">{t("webinar.presentersFull")}</p>
      : <form onSubmit={(e) => { e.preventDefault(); add(); }}>
        <label>{t("webinar.presenterName")}<input value={name} maxLength={64} onChange={(e) => setName(e.target.value)} /></label>
        <label>{t("webinar.presenterEmail")}<input type="email" value={email} maxLength={320} onChange={(e) => setEmail(e.target.value)} /></label>
        <button type="submit" disabled={!name.trim() || !email.trim()}>{t("webinar.addPresenter")}</button>
      </form>}
    {error && <p role="alert">{error}</p>}
  </fieldset>;
}
