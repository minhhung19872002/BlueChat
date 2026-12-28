import { useEffect, useRef } from "react";
import { onLeaving } from "../../api/leaving";

/** What is written in one box of a channel. */
export interface PostDraft { subject: string; text: string; html: string;
  /** Attached files that are uploaded, and the choices of a new post: announcement colour, banner image, other channels (T-966). */
  files?: DraftFile[]; color?: string | null; banner?: DraftFile | null; alsoIn?: string[]; repliesLimited?: boolean; importance?: number }
export interface DraftFile { id: string; name: string }

/** Where a channel's boxes keep what is not sent yet (T-943); `postId` is null for a new post. */
export interface PostDrafts {
  /** The drafts kept so far are known. */
  ready: boolean;
  of: (postId: string | null) => PostDraft | null;
  save: (postId: string | null, draft: PostDraft) => void;
}

const SAVE_DELAY_MS = 800;
const EMPTY: PostDraft = { subject: "", text: "", html: "" };
const isWritten = (draft: PostDraft) => Boolean(draft.text.trim() || draft.subject.trim());
export const isBlank = (draft: PostDraft) => !isWritten(draft) && !draft.files?.length;
const keyOf = (draft: PostDraft) => isBlank(draft) ? ""
  : JSON.stringify([draft.subject, draft.text, draft.html, draft.files?.map((file) => file.id) ?? [], draft.color ?? null, draft.banner?.id ?? null, draft.alsoIn ?? [], draft.repliesLimited === true, draft.importance ?? 0]);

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
    // Emptied by a send (its files stay in the box until it is in): what was kept goes only once the message is in.
    if (!store.current || key === saved.current || (!isWritten(latest.current) && onTheWay.current > 0)) return;
    pending.current = true;
    timer.current = window.setTimeout(() => write(latest.current), SAVE_DELAY_MS);
  }, [key]); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    gone.current = false;
    const stop = onLeaving(() => { if (pending.current) write(latest.current); });
    return () => {
      stop();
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
    failed: (message: Omit<Partial<PostDraft>, "html"> & { text: string; html: string | null }) => {
      onTheWay.current--;
      const since = latest.current;
      const files = [...message.files ?? [], ...since.files ?? []];
      if (!gone.current || (!message.text.trim() && !message.subject && files.length === 0)) return;
      write({ ...since, ...message, ...(files.length > 0 ? { files } : {}), subject: message.subject || since.subject, text: [message.text, since.text].filter((text) => text.trim()).join("\n"), html: `${message.html ?? ""}${since.html}` });
    },
    /** A file finished uploading; when its box is gone by now, it joins what is kept. */
    added: (file: DraftFile) => {
      if (!gone.current) return;
      latest.current = { ...latest.current, files: [...latest.current.files ?? [], file] };
      if (onTheWay.current === 0) write(latest.current);
    },
    /** Sent or thrown away: nothing is kept. */
    forget: () => write(EMPTY),
  };
}
