import { QaPanel } from "../../media/QaPanel";
import "../../media/calls.css";
import "./EventQaSheet.css";

/**
 * An event's Q&A before or after it (T-872; Microsoft Support "Manage upcoming events in the Microsoft Teams Events app", read 2026-12-21:
 * "Encourage participation and engagement leading up to an event with Q&A"): the same Q&A as in the call, opened from the calendar.
 */
export function EventQaSheet({ meetingId, organizer, onClose }: { meetingId: string; organizer: boolean; onClose: () => void }) {
  return <div className="bc-qa-sheet" onKeyDown={(e) => { if (e.key === "Escape") onClose(); }}>
    <QaPanel meetingId={meetingId} organizer={organizer} onClose={onClose} />
  </div>;
}
