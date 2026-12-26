import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { PersonFace } from "../../presence/PersonPhoto";
import "./SharedWith.css";

export interface SharedPerson { userId: string; displayName: string }

/**
 * Who a recording or a recap is shared with, with "Remove" beside each and one button for all (T-921; Microsoft Support "Manage sharing and
 * permissions in OneDrive and SharePoint", read 2026-12-22). Nothing shows to someone who may not manage it: the list is refused.
 */
export function SharedWith({ queryKey, load, remove }: {
  queryKey: readonly unknown[]; load: () => Promise<SharedPerson[]>;
  /** Ends one person's access, or everyone's (null); gives back who is left. */
  remove: (userId: string | null) => Promise<SharedPerson[]>;
}) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  const people = useQuery({ queryKey, queryFn: load, retry: false }).data ?? [];
  if (people.length === 0) return null;
  const end = (userId: string | null) => {
    if (userId === null && !window.confirm(t("sharedWith.confirmAll"))) return;
    setBusy(true);
    setFailed(false);
    void remove(userId).then((left) => { queryClient.setQueryData(queryKey, left); }).catch(() => setFailed(true)).finally(() => setBusy(false));
  };
  return <section className="bc-shared-with" aria-label={t("sharedWith.title")}>
    <h3>{t("sharedWith.title")} ({people.length})</h3>
    <ul>{people.map((person) => <li key={person.userId}><span><PersonFace userId={person.userId} name={person.displayName} />{person.displayName}</span>
      <button type="button" disabled={busy} aria-label={t("sharedWith.removeName", { name: person.displayName })} onClick={() => end(person.userId)}>
        {t("sharedWith.remove")}</button></li>)}</ul>
    {people.length > 1 && <button type="button" disabled={busy} onClick={() => end(null)}>{t("sharedWith.removeAll")}</button>}
    <p>{t("sharedWith.note")}</p>
    {failed && <p role="alert">{t("sharedWith.failed")}</p>}
  </section>;
}
