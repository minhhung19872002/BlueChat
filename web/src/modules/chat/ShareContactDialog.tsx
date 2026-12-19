import { useState } from "react";
import { useTranslation } from "react-i18next";
import type { Person } from "../../api/types";
import { PeoplePicker } from "./ChatPeople";

/**
 * "Share someone's contact info" (T-750; Microsoft Support "Share a contact in a chat or channel", read 2026-12-20): enter one or more names
 * of people in the organisation, then OK. The message carries a link to each one's contact card; unlike an @mention, no one is notified.
 */
export function ShareContactDialog({ search, onShare, onClose }: {
  search: (query: string) => Promise<Person[]>; onShare: (people: Person[]) => void; onClose: () => void;
}) {
  const { t } = useTranslation();
  const [people, setPeople] = useState<Person[]>([]);
  return <div className="bc-composer-share-contact" role="dialog" aria-label={t("composer.shareContact")}
    onKeyDown={(event) => { if (event.key === "Escape") { event.stopPropagation(); onClose(); } }}>
    <h3>{t("composer.shareContact")}</h3>
    <p>{t("composer.shareContactHelp")}</p>
    <PeoplePicker search={search} chosen={people} onChange={setPeople} />
    <div className="bc-composer-share-contact-actions">
      <button type="button" onClick={onClose}>{t("composer.cancel")}</button>
      <button type="button" className="bc-primary" disabled={people.length === 0} onClick={() => onShare(people)}>{t("composer.ok")}</button>
    </div>
  </div>;
}
