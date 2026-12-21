import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { useParams } from "react-router-dom";
import { meetingsApi, recapMeeting } from "../../api/meetings";
import { AttendanceDialog } from "./AttendanceDialog";
import { RecapDialog } from "./RecapDialog";
import { RequestRecapAccess } from "./RequestRecapAccess";
import "./CalendarWorkspace.css";

/**
 * A meeting's recap on a page of its own (T-879; Microsoft Support "Recap in Microsoft Teams", read 2026-12-21: "Open meeting recap in
 * new window"): the same recap as over the calendar, in a window that can sit beside the app. Closing it closes the window.
 */
export default function MeetingRecapPage() {
  const { t } = useTranslation();
  const { id = "" } = useParams();
  // A recap shared with me (T-881) opens without the meeting.
  const meeting = useQuery({ queryKey: ["meeting-or-recap", id], queryFn: () => meetingsApi.get(id).catch(() => meetingsApi.recap(id).then(recapMeeting)),
    enabled: id !== "", retry: false });
  const [attendance, setAttendance] = useState(false);
  if (meeting.isError) return <p role="alert" className="bc-recap-page">{t("recap.noAccess")} <RequestRecapAccess meetingId={id} /></p>;
  if (!meeting.data) return null;
  return <>
    <RecapDialog meeting={meeting.data} inPage onAttendance={() => setAttendance(true)} onClose={() => window.close()} />
    {attendance && <AttendanceDialog meeting={meeting.data} onClose={() => setAttendance(false)} />}
  </>;
}
