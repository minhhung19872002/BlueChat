import { useCallback, useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import type { CallInfo } from "../api/calls";
import { meetingsApi } from "../api/meetings";
import type { ChannelNote } from "../api/types";
import { ChannelNotePanel } from "../modules/teams/ChannelNotePanel";
import { onEvent } from "../realtime/gateway";
import { useSession } from "../store/session";

/**
 * The meeting's notes beside the call (T-173): the same shared page as a channel's notes — read, edit, and on a clash with
 * someone else's save keep your text and offer to reload. Reloads when someone else saves ("meeting.notes").
 */
export function MeetingNotesPanel({ meetingId, call, onClose }: { meetingId: string; call?: CallInfo; onClose: () => void }) {
  const { t, i18n } = useTranslation();
  const [note, setNote] = useState<ChannelNote | undefined>(undefined);
  const load = useCallback(() => void meetingsApi.notes(meetingId).then(setNote).catch(() => undefined), [meetingId]);
  useEffect(() => {
    load();
    return onEvent((event) => {
      if (event.type === "meeting.notes" && (event.payload as { meetingId?: unknown } | null)?.meetingId === meetingId) load();
    });
  }, [meetingId, load]);
  const time = new Intl.DateTimeFormat(i18n.language, { dateStyle: "short", timeStyle: "short" });
  // A meeting policy without shared notes (T-616): read them only.
  const canEdit = useSession((s) => s.me?.sharedNotes) !== false;
  return (
    <aside className="bc-call-chat bc-call-notes" aria-label={t("meetingNotes.title")}>
      <header>
        <h2>{t("meetingNotes.title")}</h2>
        <button type="button" onClick={onClose}>{t("call.dismiss")}</button>
      </header>
      <div className="bc-call-notes-body">
        <ChannelNotePanel note={note} loading={note === undefined} canEdit={canEdit} editorLabel={t("meetingNotes.title")}
          nameOf={(id) => call?.participants.find((p) => p.userId === id)?.displayName ?? ""} formatTime={(iso) => time.format(new Date(iso))}
          onSave={async (html, baseVersion) => { setNote(await meetingsApi.saveNotes(meetingId, html, baseVersion)); }} onReload={load} />
      </div>
    </aside>
  );
}
