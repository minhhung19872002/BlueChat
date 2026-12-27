import { useMemo } from "react";
import { useTranslation } from "react-i18next";
import type { CallInfo } from "../api/calls";
import { meetingsApi } from "../api/meetings";
import { SharedNotesEditor, type NotesSource } from "../modules/chat/SharedNotesEditor";
import { isPopOutWindow, popOutMeetingNotes } from "../layout/popOut";
import { useSession } from "../store/session";

/**
 * The meeting's notes beside the call (T-173): the same shared page as a channel's notes — read, edit, and on a clash with
 * someone else's save keep your text and offer to reload. Reloads when someone else saves ("meeting.notes").
 */
export function MeetingNotesPanel({ meetingId, call, onClose }: { meetingId: string; call?: CallInfo; onClose: () => void }) {
  const { t } = useTranslation();
  return (
    <aside className="bc-call-chat bc-call-notes" aria-label={t("meetingNotes.title")}>
      <header>
        <h2>{t("meetingNotes.title")}</h2>
        {!isPopOutWindow() && <button type="button" onClick={() => { popOutMeetingNotes(meetingId); onClose(); }}>{t("meetingNotes.popOut")}</button>}
        <button type="button" onClick={onClose}>{t("call.dismiss")}</button>
      </header>
      <div className="bc-call-notes-body">
        <MeetingNotesEditor meetingId={meetingId} nameOf={(id) => call?.participants.find((p) => p.userId === id)?.displayName ?? ""} />
      </div>
    </aside>
  );
}

/** The meeting's shared notes page, during the call or from the Calendar before and after it (T-697). */
export function MeetingNotesEditor({ meetingId, nameOf }: { meetingId: string; nameOf: (userId: string) => string }) {
  const { t } = useTranslation();
  // A meeting policy without shared notes (T-616): read them only.
  const canEdit = useSession((s) => s.me?.sharedNotes) !== false;
  const source = useMemo<NotesSource>(() => ({
    load: () => meetingsApi.notes(meetingId), people: () => meetingsApi.notePeople(meetingId),
    save: (html, baseVersion) => meetingsApi.saveNotes(meetingId, html, baseVersion),
    tick: (itemId, checked) => meetingsApi.checkNoteItem(meetingId, itemId, checked),
    changed: (event) => event.type === "meeting.notes" && (event.payload as { meetingId?: unknown } | null)?.meetingId === meetingId,
  }), [meetingId]);
  return <SharedNotesEditor source={source} label={t("meetingNotes.title")} canEdit={canEdit} nameOf={nameOf} />;
}
