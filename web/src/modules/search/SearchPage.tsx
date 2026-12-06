import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate, useSearchParams } from "react-router-dom";
import { api } from "../../api/client";
import { searchApi, type SearchResults, type SearchFilters } from "../../api/search";
import type { Team } from "../../api/types";

const KINDS = ["messages", "people", "teams", "files"] as const;
type Kind = (typeof KINDS)[number];
const PAGE = 50;

/**
 * The full results of a search (T-110): 50 of each kind at a time, one kind at a time, more on request for messages and files,
 * with the same filters as the search box (files, mentions of me) and, for messages and files, one team or channel (T-111).
 * Each hit opens where it is.
 */
export default function SearchPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [params, setParams] = useSearchParams();
  const query = params.get("q") ?? "";
  const kind = (KINDS as readonly string[]).includes(params.get("kind") ?? "") ? params.get("kind") as Kind : "messages";
  const [text, setText] = useState(query);
  const [results, setResults] = useState<SearchResults | null>(null);
  const [failed, setFailed] = useState(false);
  const [onlyFiles, setOnlyFiles] = useState(false);
  const [mentions, setMentions] = useState(false);
  // "team" or "team/channel"; empty for everywhere.
  const [place, setPlace] = useState("");
  const [teams, setTeams] = useState<Team[]>([]);
  const [more, setMore] = useState(false);
  const placed = kind === "messages" || kind === "files";
  useEffect(() => setText(query), [query]);
  useEffect(() => { void api.teams().then(setTeams).catch(() => undefined); }, []);
  const filters = (): SearchFilters => {
    const [teamId, channelId] = place.split("/");
    return { scope: kind, limit: PAGE, ...(onlyFiles && kind === "messages" ? { hasFile: true } : {}), ...(mentions && kind === "messages" ? { mentionsMe: true } : {}),
      ...(placed && teamId ? { teamId } : {}), ...(placed && channelId ? { channelId } : {}) };
  };
  useEffect(() => {
    if (query.trim().length < 2 && !onlyFiles && !mentions && !(placed && place)) { setResults(null); return; }
    let live = true;
    setFailed(false);
    void searchApi.search(query.trim(), filters()).then((found) => { if (live) setResults(found); }).catch(() => { if (live) setFailed(true); });
    return () => { live = false; };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [query, kind, onlyFiles, mentions, place]);
  const loadMore = () => {
    if (!results?.next || more) return;
    setMore(true);
    void searchApi.search(query.trim(), { ...filters(), cursor: results.next })
      .then((found) => setResults((shown) => shown && { ...shown, messages: [...shown.messages, ...found.messages], files: [...shown.files, ...found.files], next: found.next ?? null }))
      .catch(() => setFailed(true)).finally(() => setMore(false));
  };
  const set = (next: { q?: string; kind?: Kind }) => setParams({ q: next.q ?? query, kind: next.kind ?? kind });
  const chat = (c: string, s: number, m: string) => `/chat?c=${c}&s=${s}&m=${m}`;
  const post = (team: string, channel: string, p: string) => `/teams?team=${team}&channel=${channel}&post=${p}`;
  const count = (k: Kind) => results?.[k].length ?? 0;
  return <div className="bc-module bc-search-page">
    <section className="bc-content" aria-label={t("search.results")}>
      <form className="bc-search-page-form" role="search" onSubmit={(e) => { e.preventDefault(); set({ q: text.trim() }); }}>
        <input type="search" aria-label={t("search.label")} value={text} onChange={(e) => setText(e.target.value)} />
        <button type="submit">{t("search.go")}</button>
      </form>
      <div className="bc-search-filters" role="tablist" aria-label={t("search.kinds")}>
        {KINDS.map((k) => <button key={k} type="button" role="tab" aria-selected={kind === k} onClick={() => set({ kind: k })}>
          {t(`search.${k}`)}{results && kind === k ? ` (${count(k)}${results.next ? "+" : ""})` : ""}</button>)}
      </div>
      {placed && <div className="bc-search-filters" role="group" aria-label={t("search.filters")}>
        {kind === "messages" && <>
          <label><input type="checkbox" checked={onlyFiles} onChange={(e) => setOnlyFiles(e.target.checked)} />{t("search.filter.files")}</label>
          <label><input type="checkbox" checked={mentions} onChange={(e) => setMentions(e.target.checked)} />{t("search.filter.mentions")}</label>
        </>}
        {teams.length > 0 && <label>{t("search.place")}{" "}
          <select value={place} onChange={(e) => setPlace(e.target.value)}>
            <option value="">{t("search.everywhere")}</option>
            {teams.map((team) => <optgroup key={team.id} label={team.name}>
              <option value={team.id}>{t("search.allOfTeam", { name: team.name })}</option>
              {team.channels.map((channel) => <option key={channel.id} value={`${team.id}/${channel.id}`}>{channel.name}</option>)}
            </optgroup>)}
          </select></label>}
      </div>}
      {failed && <p role="alert">{t("search.failed")}</p>}
      {results && count(kind) === 0 && <p>{t("search.none")}</p>}
      {results && <ul className="bc-search-page-list" role="tabpanel">
        {kind === "messages" && results.messages.map((h) => <li key={h.messageId}><button type="button"
          onClick={() => navigate(h.channelId && h.teamId && h.postId ? post(h.teamId, h.channelId, h.postId) : chat(h.conversationId, h.sequence, h.messageId))}>
          <strong>{h.senderName}</strong>{h.place && <small> · {h.place}</small>} <small>{new Date(h.sentAt).toLocaleString()}</small><span>{h.text}</span></button></li>)}
        {kind === "people" && results.people.map((h) => <li key={h.userId}><button type="button"
          onClick={() => void searchApi.chatWith(h.userId).then((found) => navigate(`/chat?c=${found.id}`))}>
          <strong>{h.displayName}</strong>{h.email && <small> · {h.email}</small>}</button></li>)}
        {kind === "teams" && results.teams.map((h) => <li key={`${h.teamId}-${h.channelId ?? ""}`}><button type="button"
          onClick={() => navigate(h.channelId ? `/teams?team=${h.teamId}&channel=${h.channelId}` : `/teams?team=${h.teamId}`)}>
          <strong>{h.channelName ?? h.teamName}</strong>{h.channelName && <small> · {h.teamName}</small>}</button></li>)}
        {kind === "files" && results.files.map((h) => <li key={`${h.fileId}-${h.messageId}`}><button type="button"
          onClick={() => navigate(h.channelId && h.teamId ? post(h.teamId, h.channelId, h.conversationId) : chat(h.conversationId, h.sequence, h.messageId))}>
          <strong>{h.name}</strong>{h.place && <small> · {h.place}</small>}</button></li>)}
      </ul>}
      {results?.next && placed && <button type="button" className="bc-search-more" disabled={more} onClick={loadMore}>{t("search.more")}</button>}
    </section>
  </div>;
}
