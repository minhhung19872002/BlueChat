import { BarChartOutlined } from "@ant-design/icons";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/errors";
import { pollsApi, type PollInfo, type PollResults } from "../../api/polls";
import { onEvent } from "../../realtime/gateway";
import "./PollCard.css";

/** A poll on its message (T-041): choose and submit (again, to change it, while open); results as the creator allowed. */
export function PollCard({ poll }: { poll: PollInfo }) {
  const { t } = useTranslation();
  const [results, setResults] = useState<PollResults | null>(null);
  const [chosen, setChosen] = useState<number[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  useEffect(() => {
    let live = true;
    const load = () => { void pollsApi.results(poll.id).then((loaded) => { if (live) { setResults(loaded); setChosen((current) => current.length ? current : loaded.myChoices); } }).catch(() => undefined); };
    load();
    const off = onEvent((event) => { if (event.type === "poll.changed" && (event.payload as { pollId?: string } | undefined)?.pollId === poll.id) load(); });
    return () => { live = false; off(); };
  }, [poll.id]);
  const closed = results?.closed ?? poll.closed;
  const toggle = (id: number) => setChosen((current) => poll.multipleSelections
    ? current.includes(id) ? current.filter((item) => item !== id) : [...current, id]
    : [id]);
  const run = async (action: () => Promise<PollResults>) => {
    setBusy(true);
    setError(null);
    try { setResults(await action()); } catch (failure) { setError(failure instanceof ApiError ? failure.title : t("people.failed")); } finally { setBusy(false); }
  };
  const total = results?.counts ? Object.values(results.counts).reduce((sum, count) => sum + count, 0) : 0;
  const voted = (results?.myChoices.length ?? 0) > 0;
  return <section className="bc-poll" aria-label={t("poll.label", { question: poll.question })}>
    <header><BarChartOutlined aria-hidden="true" /><strong>{poll.question}</strong>{closed && <span className="bc-poll-closed">{t("poll.closed")}</span>}</header>
    <ul>{poll.options.map((option) => {
      const count = results?.counts?.[String(option.id)] ?? 0;
      const share = total > 0 ? Math.round((count / total) * 100) : 0;
      return <li key={option.id}>
        <label><input type={poll.multipleSelections ? "checkbox" : "radio"} name={`bc-poll-${poll.id}`} disabled={closed || busy}
          checked={chosen.includes(option.id)} onChange={() => toggle(option.id)} />{option.text}</label>
        {results?.counts && <span className="bc-poll-bar" aria-label={t("poll.share", { count, percent: share })}><span><span style={{ inlineSize: `${share}%` }} /></span><small>{count}</small></span>}
      </li>;
    })}</ul>
    {!closed && <button type="button" className="bc-people-primary" disabled={busy || chosen.length === 0}
      onClick={() => void run(() => pollsApi.vote(poll.id, chosen))}>{t(voted ? "poll.change" : "poll.vote")}</button>}
    <p className="bc-poll-status">{t("poll.responses", { count: results?.responses ?? 0 })}{voted && !results?.counts ? ` · ${t("poll.voted")}` : ""}</p>
    {results?.voters && results.voters.length > 0 && <details><summary>{t("poll.whoVoted")}</summary><ul>{results.voters.map((voter) =>
      <li key={voter.userId}>{voter.displayName}: {voter.choices.map((choice) => poll.options.find((option) => option.id === choice)?.text).join(", ")}</li>)}</ul></details>}
    {results?.isCreator && !closed && <button type="button" className="bc-chat-action" disabled={busy} onClick={() => void run(() => pollsApi.close(poll.id))}>{t("poll.close")}</button>}
    {error && <p className="bc-composer-error" role="alert">{error}</p>}
  </section>;
}
