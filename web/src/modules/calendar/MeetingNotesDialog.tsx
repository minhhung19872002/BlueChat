import { useTranslation } from "react-i18next";
import type { Meeting } from "../../api/meetings";
import { MeetingNotesEditor } from "../../media/MeetingNotesPanel";
import "./CalendarWorkspace.css";

/**
 * The meeting's notes from the Calendar (T-697; Microsoft Support "Take meeting notes in Microsoft Teams", read 2026-12-15: "Add an
 * agenda" in the meeting's details, "Updates to the agenda will save and appear to other people automatically", and "Meeting notes are
 * saved automatically and can be viewed and edited after the meeting ends."): the same shared page as in the call, before and after it.
 */
export function MeetingNotesDialog({ meeting, onClose }: { meeting: Meeting; onClose: () => void }) {
  const { t } = useTranslation();
  return (
    <div className="bc-meeting-dialog bc-meeting-notes" role="dialog" aria-label={t("meetingNotes.titleOf", { title: meeting.title })}>
      <h2>{t("meetingNotes.titleOf", { title: meeting.title })}</h2>
      <MeetingNotesEditor meetingId={meeting.id} nameOf={() => ""} />
      <div className="bc-meeting-dialog-actions"><button type="button" onClick={onClose}>{t("call.dismiss")}</button></div>
    </div>
  );
}
