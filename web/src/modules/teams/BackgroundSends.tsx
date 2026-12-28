import { useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import { useAskBeforeLeaving } from "../chat/useAskBeforeLeaving";
import type { PostDraft, useKeptDraft } from "./useKeptDraft";

/** The files a message took with it when it left the box, some of them still uploading. */
export interface LeftFiles {
  names: string[];
  /** The files' ids once all are in; those that failed before go again. */
  ready: () => Promise<string[]>;
  /** What is in so far, for the draft. */
  done: () => { id: string; name: string }[];
}

interface Job { id: string; title: string; names: string; error: string | null; draft: PostDraft; run: () => void }

/**
 * Messages of a channel whose files are still uploading (T-1035; Microsoft Support "What's new in Microsoft Teams", August-September 2026, read
 * 2026-12-28: "Keep conversations moving while files upload" — files upload in the background in chats, channels and meetings, and the message
 * appears once they are ready). The box is free at once; each such message has a line here until it is in, to try again or give up when it fails.
 */
export function useBackgroundSends(kept?: Pick<ReturnType<typeof useKeptDraft>, "leaving" | "sent" | "failed">) {
  const { t } = useTranslation();
  const [jobs, setJobs] = useState<Job[]>([]);
  const latest = useRef(kept);
  latest.current = kept;
  useAskBeforeLeaving(jobs.length > 0);
  const start = (draft: PostDraft, files: LeftFiles, post: (fileIds: string[]) => Promise<void>) => {
    const id = crypto.randomUUID();
    const drop = () => setJobs((current) => current.filter((job) => job.id !== id));
    const run = () => {
      latest.current?.leaving();
      setJobs((current) => current.map((job) => job.id === id ? { ...job, error: null } : job));
      void files.ready().then(post).then(() => { latest.current?.sent(); drop(); }, (failure: unknown) => {
        latest.current?.failed({ ...draft, files: files.done() });
        const error = failure instanceof ApiError || failure instanceof UploadFailed ? (failure instanceof ApiError ? failure.title : failure.message) : t("people.failed");
        setJobs((current) => current.map((job) => job.id === id ? { ...job, error } : job));
      });
    };
    setJobs((current) => [...current, { id, title: draft.subject || draft.text.slice(0, 60), names: files.names.join(", "), error: null, draft, run }]);
    run();
  };
  // Given up: the draft that was kept for it goes, unless something else is written by now.
  const giveUp = (job: Job) => { latest.current?.leaving(); latest.current?.sent(); setJobs((current) => current.filter((other) => other.id !== job.id)); };
  const list = jobs.length === 0 ? null : <ul className="bc-post-sending" aria-label={t("posts.sending")}>{jobs.map((job) => <li key={job.id} role={job.error ? "alert" : "status"}>
    <span><strong>{job.title || job.names}</strong> {job.error ?? t("posts.sendsAfterUpload", { names: job.names })}</span>
    {job.error && <>
      <button type="button" className="bc-chat-action" onClick={job.run}>{t("posts.sendAgain")}</button>
      <button type="button" className="bc-chat-action" onClick={() => giveUp(job)}>{t("posts.giveUp")}</button>
    </>}
  </li>)}</ul>;
  return { start, list };
}

/** Files that did not get in; the message says which. */
export class UploadFailed extends Error {}
