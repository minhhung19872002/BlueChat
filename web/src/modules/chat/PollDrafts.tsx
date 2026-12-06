import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { pollsApi, type PollDraft } from "../../api/polls";
import { PollDialog } from "./PollDialog";

/**
 * Polls prepared for a meeting (T-171): before it (calendar) they are written and removed; during it (call chat) those who
 * run it launch each one into the meeting's chat, once.
 */
export function PollDrafts({ meetingId, mode }: { meetingId: string; mode: "prepare" | "launch" }) {
  const { t } = useTranslation();
  const [drafts, setDrafts] = useState<PollDraft[]>([]);
  const [adding, setAdding] = useState(false);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    let live = true;
    void pollsApi.drafts(meetingId).then((list) => { if (live) setDrafts(list); }).catch(() => undefined);
    return () => { live = false; };
  }, [meetingId]);
  const replace = (draft: PollDraft) => setDrafts((list) => list.map((d) => (d.id === draft.id ? draft : d)));
  const waiting = mode === "launch" ? drafts.filter((d) => !d.launchedMessageId) : drafts;
  if (mode === "launch" && waiting.length === 0) return null;
  return <section className="bc-poll-drafts" aria-label={t("poll.prepared")}>
    <h3>{t("poll.prepared")}</h3>
    {waiting.length === 0 && <p>{t("poll.nonePrepared")}</p>}
    <ul>{waiting.map((d) => <li key={d.id}>
      <span>{d.question}</span>{d.launchedMessageId && <small> · {t("poll.launched")}</small>}
      {mode === "launch" ? <button type="button" onClick={() => void pollsApi.launchDraft(meetingId, d.id).then(replace).catch(() => setFailed(true))}>
        {t("poll.launch")}</button>
        : <button type="button" aria-label={t("poll.removePrepared", { question: d.question })}
          onClick={() => void pollsApi.removeDraft(meetingId, d.id).then(() => setDrafts((list) => list.filter((x) => x.id !== d.id))).catch(() => setFailed(true))}>
          {t("poll.remove")}</button>}
    </li>)}</ul>
    {mode === "prepare" && <button type="button" onClick={() => setAdding(true)}>{t("poll.prepare")}</button>}
    {failed && <p role="alert">{t("people.failed")}</p>}
    <PollDialog open={adding} onClose={() => setAdding(false)}
      onCreate={async (poll) => { const draft = await pollsApi.addDraft(meetingId, poll); setDrafts((list) => [...list, draft]); }} />
  </section>;
}
