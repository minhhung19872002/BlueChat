import { useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import type { ChannelNote } from "../../api/types";
import { RichEditor } from "../chat/RichEditor";
import { SafeHtml } from "../chat/SafeHtml";

/** A channel's Notes tab (T-084): read the shared page, edit it, and on a clash with someone else's save keep your text
 * and offer to reload. */
export function ChannelNotePanel({ note, loading, canEdit, nameOf, formatTime, onSave, onReload, editorLabel }: {
  note: ChannelNote | undefined;
  loading: boolean;
  canEdit: boolean;
  nameOf: (userId: string) => string;
  formatTime: (iso: string) => string;
  onSave: (html: string, baseVersion: number) => Promise<void>;
  onReload: () => void;
  /** What the editor is named for screen readers; a channel's note unless told otherwise (BUG-116). */
  editorLabel?: string;
}) {
  const { t } = useTranslation();
  const [editing, setEditing] = useState(false);
  const [html, setHtml] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [conflict, setConflict] = useState(false);
  const [busy, setBusy] = useState(false);
  if (loading || !note) return <p className="bc-teams-status">{t("app.loading")}</p>;
  const save = async () => {
    setBusy(true);
    setError(null);
    try {
      await onSave(html, note.version);
      setEditing(false);
      setConflict(false);
    } catch (failure) {
      setConflict(failure instanceof ApiError && failure.code === "note_changed");
      setError(failure instanceof ApiError ? failure.title : t("people.failed"));
    } finally { setBusy(false); }
  };
  return <div className="bc-channel-note">
    {note.updatedBy && note.updatedAt && <p className="bc-teams-status">{t("notes.lastEdit", { name: nameOf(note.updatedBy), time: formatTime(note.updatedAt) })}</p>}
    {editing ? <>
      <RichEditor label={editorLabel ?? t("notes.editor")} initialHtml={note.html} showToolbar onChange={(value) => setHtml(value)} onSubmit={() => void save()} />
      {error && <p className="bc-composer-error" role="alert">{error}</p>}
      <div className="bc-post-new-actions">
        {conflict && <button type="button" className="bc-chat-action" onClick={() => { setEditing(false); setConflict(false); setError(null); onReload(); }}>{t("notes.reload")}</button>}
        <button type="button" className="bc-chat-action" onClick={() => { setEditing(false); setError(null); }}>{t("posts.cancel")}</button>
        <button type="button" className="bc-people-primary" disabled={busy} onClick={() => void save()}>{t("teams.save")}</button>
      </div>
    </> : <>
      {note.html ? <SafeHtml className="bc-post-body bc-message-body" html={note.html} /> : <p className="bc-teams-status">{t("notes.empty")}</p>}
      {canEdit && <button type="button" className="bc-people-primary" onClick={() => { setHtml(note.html); setEditing(true); }}>{t("notes.edit")}</button>}
    </>}
  </div>;
}
