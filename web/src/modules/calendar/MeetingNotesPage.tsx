import { useQuery } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { useParams } from "react-router-dom";
import { meetingsApi } from "../../api/meetings";
import { MeetingNotesEditor } from "../../media/MeetingNotesPanel";
import "./CalendarWorkspace.css";

/**
 * The meeting's notes on a page of their own (T-702; Microsoft Support "Take meeting notes in Microsoft Teams", read 2026-12-15:
 * "In the Meeting notes pane, select More actions > Open in new window"): opened from the call's notes in another window, so the
 * notes and the meeting can sit side by side. The same shared page as in the call; it reloads when someone else saves.
 */
export default function MeetingNotesPage() {
  const { t } = useTranslation();
  const { id = "" } = useParams();
  const meeting = useQuery({ queryKey: ["meeting", id], queryFn: () => meetingsApi.get(id), enabled: id !== "" });
  const title = meeting.data?.title;
  return (
    <section className="bc-meeting-notes-page" aria-label={title ? t("meetingNotes.titleOf", { title }) : t("meetingNotes.title")}>
      <h1>{title ? t("meetingNotes.titleOf", { title }) : t("meetingNotes.title")}</h1>
      <MeetingNotesEditor meetingId={id} nameOf={() => ""} />
    </section>
  );
}
