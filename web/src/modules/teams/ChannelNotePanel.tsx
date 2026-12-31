import { useCallback, useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import type { ChannelNote } from "../../api/types";
import { onLeaving } from "../../api/leaving";
import { useAskBeforeLeaving } from "../chat/useAskBeforeLeaving";
import { RichEditor, type MentionItem, type RichEditorHandle } from "../chat/RichEditor";
import { SafeHtml } from "../chat/SafeHtml";

/** The most a page going away can still send: browsers refuse a larger "keepalive" body (64 KB, all such requests together). */
const LEAVING_BYTES = 48_000;
/** What is written is saved this long after the first letter not saved yet, so about this often while someone writes. */
const SAVE_AFTER = 2000;
/** A save that did not get through is tried again after this long. */
const TRY_AGAIN = 10_000;
/** An input method is composing a letter: what others wrote waits this long. */
const COMPOSING_AGAIN = 400;
/** How many times one save is tried anew because someone else saved just before. */
const CLASHES = 5;

/**
 * A page of notes several people write (T-084, T-173, T-1023): read it, or write in it. "Meeting notes are saved automatically" (Microsoft
 * Support "Take meeting notes in Microsoft Teams", read 2026-12-15): what is written is saved as it goes, and what others save meanwhile
 * appears in the text being written (T-1041, docs/00 D159).
 */
export function ChannelNotePanel({ note, loading, canEdit, nameOf, formatTime, onSave, latest, editorLabel, checklist }: {
  note: ChannelNote | undefined;
  loading: boolean;
  canEdit: boolean;
  nameOf: (userId: string) => string;
  formatTime: (iso: string) => string;
  /** Saves the text over the version it started from, and gives the page as it is kept. Also called for text not saved yet when this is gone
   * from the screen, or the page itself closes (BUG-375). */
  onSave: (html: string, baseVersion: number) => Promise<ChannelNote>;
  /** The page as it is now. */
  latest: () => Promise<ChannelNote>;
  /** What the editor is named for screen readers; a channel's note unless told otherwise (BUG-116). */
  editorLabel?: string;
  /** Mentions and checklists (T-982), where the note has them: a meeting's. */
  checklist?: {
    mentionItems: MentionItem[];
    onEdit: () => void;
    /** Ticks one item at once, without editing the page. */
    onTick: (itemId: string, checked: boolean) => Promise<void>;
  };
}) {
  const { t } = useTranslation();
  const [editing, setEditing] = useState(false);
  const [html, setHtml] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [state, setState] = useState<"saved" | "saving" | null>(null);
  const [busy, setBusy] = useState(false);
  const editor = useRef<RichEditorHandle>(null);
  /** The text being written: `base` is the version it has taken in, `dirty` whether it holds words not saved. */
  const text = useRef<{ html: string; base: { html: string; version: number }; dirty: boolean; merge?: (before: string, after: string, mine: string) => string } | null>(null);
  const news = useRef(note);
  news.current = note;
  const failed = (failure: unknown) => setError(failure instanceof ApiError ? failure.title : t("people.failed"));
  const source = useRef({ onSave, latest, failed });
  source.current = { onSave, latest, failed };
  const running = useRef<Promise<void> | null>(null);
  const timer = useRef<number | undefined>(undefined);
  const again = useRef<number | undefined>(undefined);
  const merging = useRef(false);

  /** Takes a saved version into the text being written; false when that has to wait. */
  const takeIn = useCallback((saved: { html: string; version: number }): boolean => {
    const now = text.current;
    if (!now || saved.version < now.base.version || saved.html === now.base.html) {
      if (now && saved.version > now.base.version) now.base = { html: saved.html, version: saved.version };
      return true;
    }
    if (editor.current?.merge) {
      merging.current = true;
      try { if (!editor.current.merge(now.base.html, saved.html)) return false; } finally { merging.current = false; }
    } else if (now.merge) now.html = now.merge(now.base.html, saved.html, now.html);
    else return false;
    now.base = { html: saved.html, version: saved.version };
    return true;
  }, []);

  /** What others saved, while no save of mine is on its way: its answer says which of the words are mine. */
  const hear = useCallback(() => {
    window.clearTimeout(again.current);
    if (running.current || !news.current || !text.current || news.current.version <= text.current.base.version) return;
    if (!takeIn(news.current)) again.current = window.setTimeout(hear, COMPOSING_AGAIN);
  }, [takeIn]);

  /** Saves what is written; `everything` also what is written meanwhile. Throws what the server refused. */
  const save = useCallback((everything = false): Promise<void> => {
    window.clearTimeout(timer.current);
    timer.current = undefined;
    if (running.current) return running.current.then(() => save(everything));
    if (!text.current?.dirty) return Promise.resolve();
    const run = async () => {
      setState("saving");
      for (let clashes = 0; text.current?.dirty;) {
        const now = text.current;
        const sent = now.html;
        now.dirty = false;
        try {
          const saved = await source.current.onSave(sent, now.base.version);
          // The page as I sent it, then as it is kept (a new checklist item has its id there).
          now.base = { html: sent, version: saved.version };
          takeIn(saved);
          if (!everything) break;
        } catch (failure) {
          now.dirty = true;
          if (!(failure instanceof ApiError && failure.code === "note_changed") || ++clashes > CLASHES) throw failure;
          const kept = await source.current.latest();
          while (!takeIn(kept)) await new Promise((go) => window.setTimeout(go, COMPOSING_AGAIN));
        }
      }
      setState("saved");
      setError(null);
    };
    const started = run().catch((failure: unknown) => {
      setState(null);
      source.current.failed(failure);
      // Out of reach for a while: tried again without waiting for the next letter, as long as the editor is there.
      if (editor.current && !(failure instanceof ApiError && failure.status >= 400 && failure.status < 500)) {
        timer.current ??= window.setTimeout(() => void save().catch(() => undefined), TRY_AGAIN);
      }
      throw failure;
    }).finally(() => { running.current = null; hear(); });
    running.current = started;
    return started;
  }, [hear, takeIn]);

  useEffect(() => { if (editing) hear(); }, [editing, note, hear]);
  useEffect(() => {
    const leave = () => {
      void save(true).catch(() => undefined);
    };
    const off = onLeaving(leave);
    return () => { off(); window.clearTimeout(again.current); leave(); };
  }, [save]);
  // Too long to be sent while the page closes: the browser asks first.
  useAskBeforeLeaving(editing && text.current?.dirty === true && new Blob([html]).size > LEAVING_BYTES);

  if (loading || !note) return <p className="bc-teams-status">{t("app.loading")}</p>;
  const edit = () => {
    text.current = { html: note.html, base: note, dirty: false };
    setHtml(note.html);
    setError(null);
    setState(null);
    setEditing(true);
    checklist?.onEdit();
  };
  const write = (value: string) => {
    const now = text.current;
    if (!now) return;
    now.html = value;
    now.merge ??= editor.current?.merger?.();
    setHtml(value);
    // What was merged in is saved already.
    if (merging.current) return;
    now.dirty = true;
    timer.current ??= window.setTimeout(() => void save().catch(() => undefined), SAVE_AFTER);
  };
  const stop = () => {
    window.clearTimeout(timer.current);
    timer.current = undefined;
    text.current = null;
    setError(null);
    setEditing(false);
  };
  const done = async () => {
    setBusy(true);
    try {
      await save(true);
      stop();
    } catch { /* said above; the text stays */ } finally { setBusy(false); }
  };
  const tick = async (itemId: string, checked: boolean) => {
    setError(null);
    try {
      await checklist!.onTick(itemId, checked);
      return true;
    } catch (failure) {
      failed(failure);
      void latest().catch(() => undefined);
      return false;
    }
  };
  return <div className="bc-channel-note">
    {note.updatedBy && note.updatedAt && <p className="bc-teams-status">{t("notes.lastEdit", { name: nameOf(note.updatedBy), time: formatTime(note.updatedAt) })}</p>}
    {editing ? <>
      <RichEditor ref={editor} checklist={checklist !== undefined} mentionItems={checklist?.mentionItems ?? []} label={editorLabel ?? t("notes.editor")}
        initialHtml={note.html} showToolbar onChange={write} onSubmit={() => void done()} />
      {error && <p className="bc-composer-error" role="alert">{error}</p>}
      <div className="bc-post-new-actions">
        <span className="bc-teams-status" role="status">{state === "saving" ? t("notes.saving") : state === "saved" ? t("notes.saved") : ""}</span>
        {error && <button type="button" className="bc-chat-action" onClick={stop}>{t("notes.discard")}</button>}
        <button type="button" className="bc-people-primary" disabled={busy} onClick={() => void done()}>{t("notes.done")}</button>
      </div>
    </> : <>
      {note.html ? <SafeHtml className="bc-post-body bc-message-body" html={note.html}
        {...(checklist ? { checklist: canEdit ? { onTick: tick } : {} } : {})} /> : <p className="bc-teams-status">{t("notes.empty")}</p>}
      {error && <p className="bc-composer-error" role="alert">{error}</p>}
      {canEdit && <button type="button" className="bc-people-primary" onClick={edit}>{t("notes.edit")}</button>}
    </>}
  </div>;
}
