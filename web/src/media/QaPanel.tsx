import { CheckOutlined, LikeOutlined } from "@ant-design/icons";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { meetingsApi, QuestionState, type MeetingQuestion } from "../api/meetings";
import { onEvent } from "../realtime/gateway";

/**
 * A meeting's Q&A beside the call (T-172): ask, vote (once each), see the most voted first; the organiser publishes
 * questions waiting for review, dismisses them and marks them answered. The list is refetched on "meeting.qa".
 */
export function QaPanel({ meetingId, organizer, onClose }: { meetingId: string; organizer: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const [questions, setQuestions] = useState<MeetingQuestion[]>([]);
  const [text, setText] = useState("");
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    let live = true;
    const load = () => void meetingsApi.questions(meetingId).then((list) => { if (live) setQuestions(list); }).catch(() => undefined);
    load();
    const off = onEvent((event) => {
      if (event.type === "meeting.qa" && (event.payload as { meetingId?: unknown } | null)?.meetingId === meetingId) load();
    });
    return () => { live = false; off(); };
  }, [meetingId]);

  const replace = (q: MeetingQuestion) => setQuestions((list) => list.map((x) => (x.id === q.id ? q : x)));
  const act = (promise: Promise<MeetingQuestion>) => void promise.then(replace).catch(() => setFailed(true));
  const ask = () => {
    const body = text.trim();
    if (!body) return;
    setText("");
    setFailed(false);
    void meetingsApi.ask(meetingId, body).then((q) => setQuestions((list) => [...list.filter((x) => x.id !== q.id), q]))
      .catch(() => { setText(body); setFailed(true); });
  };

  const waiting = questions.filter((q) => q.state === QuestionState.Pending);
  // Unanswered first, then by votes, then oldest first.
  const published = questions.filter((q) => q.state === QuestionState.Published)
    .sort((a, b) => Number(a.answered) - Number(b.answered) || b.votes - a.votes || a.askedAt.localeCompare(b.askedAt));

  const item = (q: MeetingQuestion) => (
    <li key={q.id} className={q.answered ? "is-answered" : ""}>
      <p>{q.text}</p>
      <small>{q.authorName || t("qa.someone")}{q.answered && <> · <CheckOutlined aria-hidden="true" /> {t("qa.answered")}</>}</small>
      <div>
        {q.state === QuestionState.Published && <button type="button" aria-pressed={q.votedByMe}
          aria-label={t(q.votedByMe ? "qa.unvote" : "qa.vote", { count: q.votes })} onClick={() => act(meetingsApi.vote(q.id, !q.votedByMe))}>
          <LikeOutlined aria-hidden="true" /> {q.votes}</button>}
        {organizer && q.state === QuestionState.Pending && <button type="button" onClick={() => act(meetingsApi.moderateQuestion(q.id, "Publish"))}>{t("qa.publish")}</button>}
        {organizer && q.state === QuestionState.Published && <button type="button"
          onClick={() => act(meetingsApi.moderateQuestion(q.id, q.answered ? "Reopen" : "Answered"))}>{t(q.answered ? "qa.reopen" : "qa.markAnswered")}</button>}
        {organizer && <button type="button" onClick={() => void meetingsApi.moderateQuestion(q.id, "Dismiss")
          .then(() => setQuestions((list) => list.filter((x) => x.id !== q.id))).catch(() => setFailed(true))}>{t("qa.dismiss")}</button>}
      </div>
    </li>
  );

  return (
    <aside className="bc-call-chat bc-call-qa" aria-label={t("qa.title")}>
      <header>
        <h2>{t("qa.title")}</h2>
        <button type="button" onClick={onClose}>{t("call.dismiss")}</button>
      </header>
      <div className="bc-call-qa-list">
        {waiting.length > 0 && <section aria-label={t("qa.waiting")}>
          <h3>{t(organizer ? "qa.waiting" : "qa.yoursWaiting")}</h3>
          <ul>{waiting.map(item)}</ul>
        </section>}
        {published.length === 0 && waiting.length === 0 ? <p>{t("qa.empty")}</p> : <ul>{published.map(item)}</ul>}
      </div>
      {failed && <p role="alert">{t("qa.failed")}</p>}
      <form onSubmit={(event) => { event.preventDefault(); ask(); }}>
        <input aria-label={t("qa.ask")} placeholder={t("qa.ask")} value={text} maxLength={1000} onChange={(event) => setText(event.target.value)} />
        <button type="submit" disabled={!text.trim()}>{t("qa.send")}</button>
      </form>
    </aside>
  );
}
