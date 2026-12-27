import { useTranslation } from "react-i18next";
import type { Meeting } from "../../api/meetings";
import { ExternalPresenters } from "./ExternalPresenters";
import "./WebinarPage.css";
import "../calendar/CalendarWorkspace.css";

/**
 * A town hall's external presenters (T-864; Microsoft Support "Schedule a town hall in Microsoft Teams", read 2026-12-27: "Easily add up to 20
 * presenters from outside your org to your town hall."), for its organiser. A webinar has them with its registrations.
 */
export function TownHallPresentersDialog({ meeting, onClose }: { meeting: Pick<Meeting, "id" | "title">; onClose: () => void }) {
  const { t } = useTranslation();
  return <div className="bc-meeting-dialog bc-attendance bc-webinar-registrations" role="dialog" aria-label={t("townHall.externalPresentersOf", { title: meeting.title })}
    onKeyDown={(e) => { if (e.key === "Escape") onClose(); }}>
    <h2>{meeting.title}</h2>
    <ExternalPresenters meetingId={meeting.id} />
    <button type="button" onClick={onClose}>{t("meeting.done")}</button>
  </div>;
}
