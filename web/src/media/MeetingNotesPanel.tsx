import { useCallback, useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import type { CallInfo } from "../api/calls";
import { meetingsApi } from "../api/meetings";
import type { ChannelNote } from "../api/types";
import { ChannelNotePanel } from "../modules/teams/ChannelNotePanel";
import { isPopOutWindow, popOutMeetingNotes } from "../layout/popOut";
import { onEvent } from "../realtime/gateway";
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
  const { t, i18n } = useTranslation();
  const [note, setNote] = useState<ChannelNote | undefined>(undefined);
  const load = useCallback(() => void meetingsApi.notes(meetingId).then(setNote).catch(() => undefined), [meetingId]);
  useEffect(() => {
    load();
    const off = onEvent((event) => {
      if (event.type === "meeting.notes" && (event.payload as { meetingId?: unknown } | null)?.meetingId === meetingId) load();
    });
    window.addEventListener("bc:connected", load);
    return () => { off(); window.removeEventListener("bc:connected", load); };
  }, [meetingId, load]);
  const time = new Intl.DateTimeFormat(i18n.language, { dateStyle: "short", timeStyle: "short" });
  // A meeting policy without shared notes (T-616): read them only.
  const canEdit = useSession((s) => s.me?.sharedNotes) !== false;
  return <ChannelNotePanel note={note} loading={note === undefined} canEdit={canEdit} editorLabel={t("meetingNotes.title")}
    nameOf={nameOf} formatTime={(iso) => time.format(new Date(iso))}
    onSave={async (html, baseVersion) => { setNote(await meetingsApi.saveNotes(meetingId, html, baseVersion)); }} onReload={load} />;
}
