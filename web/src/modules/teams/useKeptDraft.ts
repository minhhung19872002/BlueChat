import { useEffect, useRef } from "react";

/** What is written in one box of a channel. */
export interface PostDraft { subject: string; text: string; html: string }

/** Where a channel's boxes keep what is not sent yet (T-943); `postId` is null for a new post. */
export interface PostDrafts {
  /** The drafts kept so far are known. */
  ready: boolean;
  of: (postId: string | null) => PostDraft | null;
  save: (postId: string | null, draft: PostDraft) => void;
}

const SAVE_DELAY_MS = 800;
const EMPTY: PostDraft = { subject: "", text: "", html: "" };
const isBlank = (draft: PostDraft) => !draft.text.trim() && !draft.subject.trim();
const keyOf = (draft: PostDraft) => isBlank(draft) ? "" : JSON.stringify([draft.subject, draft.text, draft.html]);

/**
 * Keeps what is typed in a box shortly after each change and when the box goes away, and gives it back once (`onFound`) when the box is
 * first shown and nothing is typed yet. While a message is on its way its text stays kept, so one that fails is never lost.
 */
export function useKeptDraft(drafts: PostDrafts | undefined, postId: string | null, content: PostDraft, onFound: (draft: PostDraft) => void) {
  const store = useRef(drafts);
  store.current = drafts;
  const latest = useRef(content);
  latest.current = content;
  const saved = useRef("");
  const onTheWay = useRef(0);
  const gone = useRef(false);
  const looked = useRef(false);
  const timer = useRef<number | undefined>(undefined);
  const pending = useRef(false);

  const write = (draft: PostDraft) => {
    window.clearTimeout(timer.current);
    pending.current = false;
    const key = keyOf(draft);
    if (key === saved.current) return;
    saved.current = key;
    store.current?.save(postId, key ? draft : EMPTY);
  };

  const ready = drafts?.ready === true;
  useEffect(() => {
    if (!ready || looked.current) return;
    looked.current = true;
    const found = store.current?.of(postId);
    if (!found || isBlank(found) || !isBlank(latest.current)) return;
    saved.current = keyOf(found);
    onFound(found);
  }, [ready]); // eslint-disable-line react-hooks/exhaustive-deps

  const key = keyOf(content);
  useEffect(() => {
    window.clearTimeout(timer.current);
    pending.current = false;
    // Emptied by a send: what was kept goes only once the message is in.
    if (!store.current || key === saved.current || (!key && onTheWay.current > 0)) return;
    pending.current = true;
    timer.current = window.setTimeout(() => write(latest.current), SAVE_DELAY_MS);
  }, [key]); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    gone.current = false;
    return () => {
      gone.current = true;
      if (pending.current) write(latest.current);
    };
  }, []); // eslint-disable-line react-hooks/exhaustive-deps

  return {
    /** A message leaves the box. */
    leaving: () => { onTheWay.current++; },
    /** It is in: nothing is kept but what was typed since. */
    sent: () => {
      onTheWay.current--;
      if (onTheWay.current === 0 && isBlank(latest.current)) write(EMPTY);
    },
    /** It could not be sent; when its box is gone by now, it is kept together with what was typed after it. */
    failed: (message: { text: string; html: string | null }) => {
      onTheWay.current--;
      if (!gone.current || !message.text.trim()) return;
      const since = latest.current;
      write({ subject: since.subject, text: [message.text, since.text].filter((text) => text.trim()).join("\n"), html: `${message.html ?? ""}${since.html}` });
    },
    /** Sent or thrown away: nothing is kept. */
    forget: () => write(EMPTY),
  };
}
