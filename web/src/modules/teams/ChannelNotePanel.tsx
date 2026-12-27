import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import type { ChannelNote } from "../../api/types";
import { onLeaving } from "../../api/leaving";
import { useAskBeforeLeaving } from "../chat/useAskBeforeLeaving";
import { applyTicks, tickChanges } from "../chat/checklist";
import { RichEditor, type MentionItem, type RichEditorHandle } from "../chat/RichEditor";
import { SafeHtml } from "../chat/SafeHtml";

/** The most a page going away can still send: browsers refuse a larger "keepalive" body (64 KB, all such requests together). */
const LEAVING_BYTES = 48_000;

/** A channel's Notes tab (T-084): read the shared page, edit it, and on a clash with someone else's save keep your text
 * and offer to reload. */
export function ChannelNotePanel({ note, loading, canEdit, nameOf, formatTime, onSave, onReload, editorLabel, checklist, onLeave }: {
  note: ChannelNote | undefined;
  loading: boolean;
  canEdit: boolean;
  nameOf: (userId: string) => string;
  formatTime: (iso: string) => string;
  onSave: (html: string, baseVersion: number) => Promise<void>;
  onReload: () => void;
  /** What the editor is named for screen readers; a channel's note unless told otherwise (BUG-116). */
  editorLabel?: string;
  /** Gone from the screen, or the page itself closed, with text written and not saved (T-1023, BUG-375): that text and the version it
   * started from. */
  onLeave: (html: string, baseVersion: number) => void;
  /** Mentions and checklists (T-982), where the note has them: a meeting's. */
  checklist?: {
    mentionItems: MentionItem[];
    onEdit: () => void;
    /** Ticks one item at once, without editing the page. */
    onTick: (itemId: string, checked: boolean) => Promise<void>;
    /** The note as it is now. */
    latest: () => Promise<ChannelNote>;
  };
}) {
  const { t } = useTranslation();
  const [editing, setEditing] = useState(false);
  const [html, setHtml] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [conflict, setConflict] = useState(false);
  const [busy, setBusy] = useState(false);
  // What this person's text started from. A save names that version, not the newest one loaded meanwhile, or it would silently replace what
  // someone else saved while they were writing (BUG-295).
  const [base, setBase] = useState<ChannelNote | null>(null);
  const editor = useRef<RichEditorHandle>(null);
  const leaving = useRef<() => void>(() => undefined);
  leaving.current = () => { if (editing && base && html !== base.html) onLeave(html, base.version); };
  useEffect(() => {
    const off = onLeaving(() => leaving.current());
    return () => { off(); leaving.current(); };
  }, []);
  // Too long to be sent while the page closes: the browser asks first.
  useAskBeforeLeaving(editing && base !== null && html !== base.html && new Blob([html]).size > LEAVING_BYTES);
  useEffect(() => {
    if (!editing || !note || !base || note.version <= base.version) return;
    // Items ticked meanwhile are no clash: they show in the text being written, which then starts from that version.
    const ticks = tickChanges(base.html, note.html);
    if (!ticks) return;
    editor.current?.setTicks?.(ticks);
    setBase(note);
  }, [editing, note, base]);
  if (loading || !note) return <p className="bc-teams-status">{t("app.loading")}</p>;
  const save = async () => {
    setBusy(true);
    setError(null);
    try {
      const from = base ?? note;
      try {
        await onSave(html, from.version);
      } catch (failure) {
        // Refused only because of ticks this window has not heard of yet: they are taken along.
        const now = checklist && failure instanceof ApiError && failure.code === "note_changed" ? await checklist.latest() : null;
        const ticks = now && tickChanges(from.html, now.html);
        if (!now || !ticks) throw failure;
        await onSave(applyTicks(html, ticks), now.version);
      }
      setEditing(false);
      setConflict(false);
    } catch (failure) {
      setConflict(failure instanceof ApiError && failure.code === "note_changed");
      setError(failure instanceof ApiError ? failure.title : t("people.failed"));
    } finally { setBusy(false); }
  };
  const tick = async (itemId: string, checked: boolean) => {
    setError(null);
    try {
      await checklist!.onTick(itemId, checked);
      return true;
    } catch (failure) {
      setError(failure instanceof ApiError ? failure.title : t("people.failed"));
      onReload();
      return false;
    }
  };
  return <div className="bc-channel-note">
    {note.updatedBy && note.updatedAt && <p className="bc-teams-status">{t("notes.lastEdit", { name: nameOf(note.updatedBy), time: formatTime(note.updatedAt) })}</p>}
    {editing ? <>
      <RichEditor ref={editor} checklist={checklist !== undefined} mentionItems={checklist?.mentionItems ?? []} label={editorLabel ?? t("notes.editor")} initialHtml={note.html} showToolbar onChange={(value) => setHtml(value)} onSubmit={() => void save()} />
      {error && <p className="bc-composer-error" role="alert">{error}</p>}
      <div className="bc-post-new-actions">
        {conflict && <button type="button" className="bc-chat-action" onClick={() => { setEditing(false); setConflict(false); setError(null); onReload(); }}>{t("notes.reload")}</button>}
        <button type="button" className="bc-chat-action" onClick={() => { setEditing(false); setConflict(false); setError(null); }}>{t("posts.cancel")}</button>
        <button type="button" className="bc-people-primary" disabled={busy} onClick={() => void save()}>{t("teams.save")}</button>
      </div>
    </> : <>
      {note.html ? <SafeHtml className="bc-post-body bc-message-body" html={note.html}
        {...(checklist ? { checklist: canEdit ? { onTick: tick } : {} } : {})} /> : <p className="bc-teams-status">{t("notes.empty")}</p>}
      {error && <p className="bc-composer-error" role="alert">{error}</p>}
      {canEdit && <button type="button" className="bc-people-primary" onClick={() => { setHtml(note.html); setBase(note); setError(null); setEditing(true); checklist?.onEdit(); }}>{t("notes.edit")}</button>}
    </>}
  </div>;
}
