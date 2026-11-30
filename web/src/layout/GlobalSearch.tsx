import { SearchOutlined } from "@ant-design/icons";
import { forwardRef, useEffect, useImperativeHandle, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router-dom";
import { searchApi, type SearchResults } from "../api/search";

export interface GlobalSearchHandle { focus: () => void }

const empty: SearchResults = { messages: [], people: [], teams: [], files: [] };

/** The search box of the top bar (spec 8.6, Ctrl+E): suggestions of each kind while typing, each opening where it is.
 * Filters narrow to messages with files or mentioning the user. */
export const GlobalSearch = forwardRef<GlobalSearchHandle>(function GlobalSearch(_, ref) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const input = useRef<HTMLInputElement>(null);
  const [query, setQuery] = useState("");
  const [open, setOpen] = useState(false);
  const [filter, setFilter] = useState<"none" | "files" | "mentions">("none");
  const [results, setResults] = useState<SearchResults>(empty);
  useImperativeHandle(ref, () => ({ focus: () => { input.current?.focus(); setOpen(true); } }));
  useEffect(() => {
    const text = query.trim();
    if (text.length < 2 && filter === "none") { setResults(empty); return; }
    let live = true;
    const timer = window.setTimeout(() => {
      void searchApi.search(text, filter === "none" ? {} : filter === "files" ? { hasFile: true, scope: "all" } : { mentionsMe: true, scope: "messages" })
        .then((found) => { if (live) setResults(found); }).catch(() => { if (live) setResults(empty); });
    }, 250);
    return () => { live = false; window.clearTimeout(timer); };
  }, [filter, query]);
  const go = (path: string) => { setOpen(false); setQuery(""); navigate(path); };
  const chat = (conversationId: string, sequence: number, messageId: string) => `/chat?c=${conversationId}&s=${sequence}&m=${messageId}`;
  const post = (teamId: string, channelId: string, postId: string) => `/teams?team=${teamId}&channel=${channelId}&post=${postId}`;
  const any = results.messages.length + results.people.length + results.teams.length + results.files.length > 0;
  return <div className="bc-search" onKeyDown={(event) => { if (event.key === "Escape") { setOpen(false); input.current?.blur(); } }}>
    <label className="bc-search-box"><SearchOutlined aria-hidden="true" />
      <input ref={input} type="search" aria-label={t("search.label")} placeholder={t("search.placeholder")} value={query}
        onFocus={() => setOpen(true)} onChange={(event) => { setQuery(event.target.value); setOpen(true); }} />
    </label>
    {open && (query.trim().length >= 2 || filter !== "none") && <div className="bc-search-results" role="region" aria-label={t("search.results")}>
      <div className="bc-search-filters" role="group" aria-label={t("search.filters")}>
        {(["none", "files", "mentions"] as const).map((value) => <button key={value} type="button" aria-pressed={filter === value}
          onClick={() => setFilter(value)}>{t(`search.filter.${value}`)}</button>)}
      </div>
      {!any && <p className="bc-search-empty">{t("search.none")}</p>}
      {results.messages.length > 0 && <section><h3>{t("search.messages")}</h3><ul>{results.messages.map((hit) => <li key={hit.messageId}>
        <button type="button" onClick={() => go(hit.channelId && hit.teamId && hit.postId ? post(hit.teamId, hit.channelId, hit.postId) : chat(hit.conversationId, hit.sequence, hit.messageId))}>
          <strong>{hit.senderName}</strong>{hit.place && <small> · {hit.place}</small>}<span>{hit.text}</span></button></li>)}</ul></section>}
      {results.people.length > 0 && <section><h3>{t("search.people")}</h3><ul>{results.people.map((hit) => <li key={hit.userId}>
        <button type="button" onClick={() => void searchApi.chatWith(hit.userId).then((found) => go(`/chat?c=${found.id}`))}>
          <strong>{hit.displayName}</strong>{hit.email && <small> · {hit.email}</small>}</button></li>)}</ul></section>}
      {results.teams.length > 0 && <section><h3>{t("search.teams")}</h3><ul>{results.teams.map((hit) => <li key={`${hit.teamId}-${hit.channelId ?? ""}`}>
        <button type="button" onClick={() => go(hit.channelId ? `/teams?team=${hit.teamId}&channel=${hit.channelId}` : `/teams?team=${hit.teamId}`)}>
          <strong>{hit.channelName ?? hit.teamName}</strong>{hit.channelName && <small> · {hit.teamName}</small>}</button></li>)}</ul></section>}
      {results.files.length > 0 && <section><h3>{t("search.files")}</h3><ul>{results.files.map((hit) => <li key={`${hit.fileId}-${hit.messageId}`}>
        <button type="button" onClick={() => go(hit.channelId && hit.teamId ? post(hit.teamId, hit.channelId, hit.conversationId) : chat(hit.conversationId, hit.sequence, hit.messageId))}>
          <strong>{hit.name}</strong>{hit.place && <small> · {hit.place}</small>}</button></li>)}</ul></section>}
    </div>}
  </div>;
});
