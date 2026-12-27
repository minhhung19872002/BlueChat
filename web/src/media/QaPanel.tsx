import { backInBox } from "../api/backInBox";
import { CheckOutlined, LikeOutlined, SmileOutlined } from "@ant-design/icons";
import { useEffect, useState, useRef } from "react";
import { useTranslation } from "react-i18next";
import { meetingsApi, QuestionState, type MeetingQuestion } from "../api/meetings";
import { onEvent } from "../realtime/gateway";

/**
 * A meeting's Q&A beside the call (T-172): ask, vote (once each), see the most voted first; the organiser publishes
 * questions waiting for review, dismisses them and marks them answered. Anyone answers a published question in writing; those
 * running the meeting may answer "as Organizer". The list is refetched on "meeting.qa".
 */
/** The emojis offered on a question (T-873); the server takes any single one. */
const QUESTION_EMOJIS = ["👍", "❤️", "😂", "😮", "👏", "💡"] as const;

export function QaPanel({ meetingId, organizer: runs, presenter = false, onClose }: {
  meetingId: string; organizer: boolean; presenter?: boolean; onClose: () => void;
}) {
  const { t } = useTranslation();
  // A presenter manages the Q&A when the organiser allows it (T-172); the server checks it on every action.
  const [presentersManage, setPresentersManage] = useState(false);
  // Whether people may ask anonymously ("Anonymous posts").
  const [anonymousAllowed, setAnonymousAllowed] = useState(false);
  const [anonymous, setAnonymous] = useState(false);
  // Whether people may reply anonymously ("Anonymous comments", T-1021).
  const [repliesAnonymous, setRepliesAnonymous] = useState(false);
  const [replyUnnamed, setReplyUnnamed] = useState(false);
  // What the list shows (T-1021): the feed, or for those who manage the Q&A what was dismissed or archived.
  const [view, setView] = useState<"feed" | "dismissed" | "archived">("feed");
  const [sort, setSort] = useState<"unanswered" | "votes">("unanswered");
  // The organiser turned the Q&A off (T-172).
  const [off, setOff] = useState(false);
  // Replies left to those who manage the Q&A (T-656).
  const [repliesOff, setRepliesOff] = useState(false);
  // Questions left to those who manage the Q&A (T-657).
  const [questionsOff, setQuestionsOff] = useState(false);
  // Votes and reactions left to those who manage the Q&A (T-874).
  const [votesOff, setVotesOff] = useState(false);
  useEffect(() => {
    let live = true;
    void meetingsApi.options(meetingId).then((o) => {
      if (!live) return;
      setPresentersManage(o.qaPresentersManage ?? false);
      setAnonymousAllowed(o.qaAnonymousPosts ?? false); setRepliesAnonymous(o.qaAnonymousComments ?? false);
      setOff(o.qaOff ?? false); setRepliesOff(o.qaRepliesOff ?? false); setQuestionsOff(o.qaQuestionsOff ?? false); setVotesOff(o.qaVotesOff ?? false);
    }).catch(() => undefined);
    const off = onEvent((event) => {
      if (event.type === "meeting.options" && (event.payload as { meetingId?: unknown } | null)?.meetingId === meetingId) {
        void meetingsApi.options(meetingId).then((o) => { if (live) { setPresentersManage(o.qaPresentersManage ?? false); setAnonymousAllowed(o.qaAnonymousPosts ?? false); setRepliesAnonymous(o.qaAnonymousComments ?? false); setOff(o.qaOff ?? false); setRepliesOff(o.qaRepliesOff ?? false); setQuestionsOff(o.qaQuestionsOff ?? false); setVotesOff(o.qaVotesOff ?? false); } })
          .catch(() => undefined);
      }
    });
    return () => { live = false; off(); };
  }, [meetingId]);
  const organizer = runs || (presenter && presentersManage);
  const askAnonymously = anonymousAllowed && anonymous;
  const [questions, setQuestions] = useState<MeetingQuestion[]>([]);
  const [text, setText] = useState("");
  const [failed, setFailed] = useState(false);
  const [replying, setReplying] = useState<string | null>(null);
  // The question whose emoji choice is open (T-873).
  const [reacting, setReacting] = useState<string | null>(null);
  const [reply, setReply] = useState("");
  const [asOrganizer, setAsOrganizer] = useState(false);
  const box = useRef({ replying, reply });
  box.current = { replying, reply };
  const sendReply = (questionId: string, inFeed: boolean) => {
    const body = reply.trim();
    if (!body) return;
    setFailed(false);
    setReply(""); // free at once: what is typed meanwhile stays (BUG-175)
    void meetingsApi.reply(questionId, body, runs && asOrganizer, inFeed && repliesAnonymous && replyUnnamed && !(runs && asOrganizer)).then((q) => {
      replace(q);
      if (box.current.replying === questionId && !box.current.reply.trim()) setReplying(null);
    }).catch(() => {
      setFailed(true);
      if (box.current.replying !== null && box.current.replying !== questionId) return;
      setReplying(questionId);
      setReply((typed) => backInBox(body, typed));
    });
  };

  useEffect(() => {
    let live = true;
    const load = () => void meetingsApi.questions(meetingId).then((list) => { if (live) setQuestions(list); }).catch(() => undefined);
    load();
    const off = onEvent((event) => {
      if (event.type === "meeting.qa" && (event.payload as { meetingId?: unknown } | null)?.meetingId === meetingId) load();
    });
    window.addEventListener("bc:connected", load);
    return () => { live = false; off(); window.removeEventListener("bc:connected", load); };
  }, [meetingId]);

  const replace = (q: MeetingQuestion) => setQuestions((list) => list.map((x) => (x.id === q.id ? q : x)));
  const act = (promise: Promise<MeetingQuestion>) => void promise.then(replace).catch(() => setFailed(true));
  const ask = () => {
    const body = text.trim();
    if (!body) return;
    setText("");
    setFailed(false);
    void meetingsApi.ask(meetingId, body, askAnonymously).then((q) => setQuestions((list) => [...list.filter((x) => x.id !== q.id), q]))
      .catch(() => { setText((typed) => backInBox(body, typed)); setFailed(true); });
  };

  /** Organizers and co-organizers download every question and its answers (T-172). */
  const exportCsv = async () => {
    try {
      const url = URL.createObjectURL(await meetingsApi.questionsCsv(meetingId));
      const link = document.createElement("a");
      link.href = url;
      link.download = "questions.csv";
      link.click();
      URL.revokeObjectURL(url);
    } catch {
      setFailed(true);
    }
  };

  const waiting = questions.filter((q) => q.state === QuestionState.Pending);
  // Unanswered first, then by votes, then oldest first.
  const published = questions.filter((q) => q.state === QuestionState.Published && !q.archived)
    .sort((a, b) => (sort === "unanswered" ? Number(a.answered) - Number(b.answered) : 0) || b.votes - a.votes || a.askedAt.localeCompare(b.askedAt));
  const shown = organizer ? view : "feed";
  const setAside = shown === "archived" ? questions.filter((q) => q.archived) : questions.filter((q) => q.state === QuestionState.Dismissed);
  const archiveAll = () => {
    if (!window.confirm(t("qa.archiveAllConfirm"))) return;
    setFailed(false);
    void meetingsApi.archiveQuestions(meetingId).then((gone) => setQuestions((list) => list.map((x) => gone.find((q) => q.id === x.id) ?? x))).catch(() => setFailed(true));
  };

  const inFeed = (q: MeetingQuestion) => q.state === QuestionState.Published && !q.archived;
  /** Under review (T-1021): those who manage the Q&A answer privately, not to an anonymous question; the person who asked answers them. */
  const mayReply = (q: MeetingQuestion) => inFeed(q) ? organizer || !repliesOff
    : q.state === QuestionState.Pending && !q.anonymous && (organizer || (q.replies ?? []).some((r) => r.private && !r.mine));

  const item = (q: MeetingQuestion) => (
    <li key={q.id} className={q.answered ? "is-answered" : ""}>
      <p>{q.text}</p>
      <small>{q.anonymous ? (q.mine ? t("qa.anonymousMine") : t("qa.anonymous")) : q.authorName || t("qa.someone")}{q.answered && <> · <CheckOutlined aria-hidden="true" /> {t("qa.answered")}</>}</small>
      <div>
        {inFeed(q) && <button type="button" aria-pressed={q.votedByMe} disabled={votesOff && !organizer}
          aria-label={t(q.votedByMe ? "qa.unvote" : "qa.vote", { count: q.votes })} onClick={() => act(meetingsApi.vote(q.id, !q.votedByMe))}>
          <LikeOutlined aria-hidden="true" /> {q.votes}</button>}
        {inFeed(q) && <span className="bc-call-qa-reactions" role="group" aria-label={t("qa.reactions")}>
          {(q.reactions ?? []).map((r) => <button key={r.emoji} type="button" aria-pressed={r.mine} disabled={votesOff && !organizer}
            aria-label={t("qa.reaction", { emoji: r.emoji, count: r.count })} onClick={() => act(meetingsApi.reactToQuestion(q.id, r.emoji, !r.mine))}>
            {r.emoji} {r.count}</button>)}
          {(!votesOff || organizer) && <button type="button" aria-expanded={reacting === q.id} aria-label={t("qa.addReaction")}
            onClick={() => setReacting(reacting === q.id ? null : q.id)}><SmileOutlined aria-hidden="true" /></button>}
          {reacting === q.id && <span role="menu" aria-label={t("qa.addReaction")}>
            {QUESTION_EMOJIS.map((e) => <button key={e} type="button" role="menuitem" aria-label={e}
              onClick={() => { setReacting(null); if (!q.reactions?.some((r) => r.emoji === e && r.mine)) act(meetingsApi.reactToQuestion(q.id, e, true)); }}>{e}</button>)}
          </span>}
        </span>}
        {organizer && !q.archived && q.state !== QuestionState.Published && <button type="button" onClick={() => act(meetingsApi.moderateQuestion(q.id, "Publish"))}>{t("qa.publish")}</button>}
        {organizer && inFeed(q) && <button type="button"
          onClick={() => act(meetingsApi.moderateQuestion(q.id, q.answered ? "Reopen" : "Answered"))}>{t(q.answered ? "qa.reopen" : "qa.markAnswered")}</button>}
        {organizer && !q.archived && q.state !== QuestionState.Dismissed && <button type="button"
          onClick={() => act(meetingsApi.moderateQuestion(q.id, "Dismiss"))}>{t("qa.dismiss")}</button>}
        {organizer && inFeed(q) && <button type="button" onClick={() => act(meetingsApi.moderateQuestion(q.id, "Archive"))}>{t("qa.archive")}</button>}
        {organizer && q.archived && <button type="button" onClick={() => act(meetingsApi.moderateQuestion(q.id, "Unarchive"))}>{t("qa.unarchive")}</button>}
        {mayReply(q) && <button type="button" aria-expanded={replying === q.id}
          onClick={() => { setReplying(replying === q.id ? null : q.id); setReply(""); }}>{t(q.state === QuestionState.Pending ? "qa.replyPrivately" : "qa.reply")}</button>}
      </div>
      {(q.replies ?? []).length > 0 && <ul className="bc-call-qa-replies" aria-label={t("qa.replies")}>
        {(q.replies ?? []).map((r) => <li key={r.id}>
          <small>{r.asOrganizer ? t("qa.organizer") : r.anonymous ? t(r.mine ? "qa.anonymousMine" : "qa.anonymous") : r.authorName || t("qa.someone")}{r.private && <> · {t("qa.private")}</>}</small>
          <p>{r.text}</p>
        </li>)}
      </ul>}
      {replying === q.id && <form className="bc-call-qa-reply" onSubmit={(event) => { event.preventDefault(); sendReply(q.id, inFeed(q)); }}>
        {q.state === QuestionState.Pending && <small>{t(organizer ? "qa.privateNote" : "qa.privateNoteMine")}</small>}
        <input aria-label={t("qa.replyTo", { question: q.text })} value={reply} maxLength={1000} onChange={(event) => setReply(event.target.value)} />
        {runs && <label><input type="checkbox" checked={asOrganizer} onChange={(event) => setAsOrganizer(event.target.checked)} />{t("qa.asOrganizer")}</label>}
        {repliesAnonymous && inFeed(q) && <label><input type="checkbox" checked={replyUnnamed && !(runs && asOrganizer)} disabled={runs && asOrganizer}
          onChange={(event) => setReplyUnnamed(event.target.checked)} />{t("qa.replyAnonymously")}</label>}
        <button type="submit" disabled={!reply.trim()}>{t("qa.sendReply")}</button>
      </form>}
    </li>
  );

  return (
    <aside className="bc-call-chat bc-call-qa" aria-label={t("qa.title")}>
      <header>
        <h2>{t("qa.title")}</h2>
        {runs && <button type="button" onClick={() => void exportCsv()}>{t("qa.export")}</button>}
        <button type="button" onClick={onClose}>{t("call.dismiss")}</button>
      </header>
      {off && <p role="status">{t("qa.off")}</p>}
      {(!off || organizer) && <>
      <div className="bc-call-qa-list">
        <div className="bc-call-qa-view">
          {organizer && <select aria-label={t("qa.show")} value={view} onChange={(event) => setView(event.target.value as typeof view)}>
            <option value="feed">{t("qa.feed")}</option>
            <option value="dismissed">{t("qa.dismissed")}</option>
            <option value="archived">{t("qa.archived")}</option>
          </select>}
          {shown === "feed" && published.length > 1 && <select aria-label={t("qa.sort")} value={sort} onChange={(event) => setSort(event.target.value as typeof sort)}>
            <option value="unanswered">{t("qa.sortUnanswered")}</option>
            <option value="votes">{t("qa.sortVotes")}</option>
          </select>}
          {organizer && shown === "feed" && published.length > 0 && <button type="button" onClick={archiveAll}>{t("qa.archiveAll")}</button>}
        </div>
        {shown !== "feed" ? (setAside.length === 0 ? <p>{t(shown === "archived" ? "qa.archivedEmpty" : "qa.dismissedEmpty")}</p> : <ul>{setAside.map(item)}</ul>) : <>
        {waiting.length > 0 && <section aria-label={t("qa.waiting")}>
          <h3>{t(organizer ? "qa.waiting" : "qa.yoursWaiting")}</h3>
          <ul>{waiting.map(item)}</ul>
        </section>}
        {published.length === 0 && waiting.length === 0 ? <p>{t("qa.empty")}</p> : <ul>{published.map(item)}</ul>}
        </>}
      </div>
      {failed && <p role="alert">{t("qa.failed")}</p>}
      {questionsOff && !organizer && <p role="status">{t("qa.questionsOff")}</p>}
      {(!questionsOff || organizer) && <form onSubmit={(event) => { event.preventDefault(); ask(); }}>
        <input aria-label={t("qa.ask")} placeholder={t("qa.ask")} value={text} maxLength={1000} onChange={(event) => setText(event.target.value)} />
        <button type="submit" disabled={!text.trim()}>{t("qa.send")}</button>
        {anonymousAllowed && <label className="bc-qa-anonymous"><input type="checkbox" checked={anonymous} onChange={(event) => setAnonymous(event.target.checked)} />
          {t("qa.askAnonymously")}</label>}
      </form>}
      </>}
    </aside>
  );
}
