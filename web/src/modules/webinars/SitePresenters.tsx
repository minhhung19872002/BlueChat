import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import type { Meeting } from "../../api/meetings";
import { uploadFile } from "../../api/tus";
import { webinarsApi, type SitePresenter } from "../../api/webinars";

/**
 * Presenters on the event site (T-865): the first six not hidden appear on the page; "To top", "To bottom" and "Hide from attendees" /
 * "Show to attendees" save at once.
 */
export function SitePresenters({ meeting }: { meeting: Pick<Meeting, "id" | "conversationId"> }) {
  const meetingId = meeting.id;
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const key = ["webinar-site-presenters", meetingId];
  const list = useQuery({ queryKey: key, queryFn: () => webinarsApi.sitePresenters(meetingId) });
  const [error, setError] = useState<string | null>(null);
  const [editing, setEditing] = useState<string | null>(null);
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
        <button type="button" aria-expanded={editing === p.id} onClick={() => setEditing(editing === p.id ? null : p.id)}>{t("webinar.editBio")}</button>
        {editing === p.id && <BioForm meeting={meeting} presenter={p} onSaved={(saved) => { queryClient.setQueryData(key, saved); setEditing(null); }} />}
      </li>;
    })}</ol>
    {error && <p role="alert">{error}</p>}
  </fieldset>;
}

/** A presenter's bio (T-868): "Fill in details about the presenter and select Save"; the organiser minds the presenter's privacy. */
function BioForm({ meeting, presenter, onSaved }: { meeting: Pick<Meeting, "id" | "conversationId">; presenter: SitePresenter;
  onSaved: (list: SitePresenter[]) => void }) {
  const { t } = useTranslation();
  const [title, setTitle] = useState(presenter.title ?? "");
  const [bio, setBio] = useState(presenter.bio ?? "");
  // "keep": the photo it has; null: none; an id: a new upload.
  const [photo, setPhoto] = useState<string | null | "keep">(presenter.photo ? "keep" : null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const fail = (e: unknown) => setError(e instanceof Error && e.message ? e.message : t("webinar.presenterFailed"));
  const submit = async () => {
    setBusy(true);
    setError(null);
    try {
      const keepPhoto = photo === "keep";
      onSaved(await webinarsApi.savePresenterBio(meeting.id, presenter.id, { title, bio, photoFileId: keepPhoto ? null : photo, keepPhoto }));
    } catch (e) {
      fail(e);
    } finally {
      setBusy(false);
    }
  };
  return <form className="bc-webinar-bio" aria-label={t("webinar.bioOf", { name: presenter.name })} onSubmit={(e) => { e.preventDefault(); void submit(); }}>
    <p className="bc-meeting-hint">{t("webinar.bioPrivacy")}</p>
    <label>{t("webinar.bioTitle")}<input value={title} maxLength={100} onChange={(e) => setTitle(e.target.value)} /></label>
    <label>{t("webinar.bioText")}<textarea value={bio} maxLength={1000} rows={4} onChange={(e) => setBio(e.target.value)} /></label>
    <label>{t("webinar.bioPhoto")}<input type="file" accept="image/png,image/jpeg,image/gif,image/webp" disabled={busy} onChange={(e) => {
      const file = e.target.files?.[0];
      if (!file) return;
      setBusy(true);
      void uploadFile(meeting.conversationId, file).then((id) => setPhoto(id)).catch(fail).finally(() => setBusy(false));
    }} /></label>
    {photo !== null && <button type="button" onClick={() => setPhoto(null)}>{t("webinar.bioRemovePhoto")}</button>}
    <button type="submit" className="bc-primary" disabled={busy}>{t("webinar.saveBio")}</button>
    {error && <p role="alert">{error}</p>}
  </form>;
}
