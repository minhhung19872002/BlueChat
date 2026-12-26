import { AppstoreOutlined, FileOutlined, UnorderedListOutlined } from "@ant-design/icons";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate, useSearchParams } from "react-router-dom";
import { api } from "../../api/client";
import { searchApi, type SearchResults, type SearchFilters } from "../../api/search";
import { ConversationType, type Team } from "../../api/types";
import { formatShortDateTime, fromLocalInput, readerTime } from "../../format";
import { PersonFace } from "../../presence/PersonPhoto";
import { useSession } from "../../store/session";
import { usePeopleSearch } from "../calls/peopleSearch";
import { GroupChatResults } from "./GroupChatResults";
import { parseSearchSyntax } from "./searchSyntax";
import { previewUrl } from "../../api/filePreview";
import { Thumbnail } from "../files/FilesWorkspace";

/** One loader per file, so a tile keeps its picture across renders (T-847: grid results show images as on the Files screen). */
const thumbnailLoaders = new Map<string, () => Promise<string>>();
function thumbnailOf(fileId: string) {
  let load = thumbnailLoaders.get(fileId);
  if (!load) {
    load = () => previewUrl(fileId);
    thumbnailLoaders.set(fileId, load);
  }
  return load;
}

const KINDS = ["messages", "people", "chats", "teams", "files"] as const;
type Kind = (typeof KINDS)[number];
/** The kinds the search API returns; group chats are found among the person's own chats (T-686). */
type ServerKind = Exclude<Kind, "chats">;
const PAGE = 50;

/**
 * The full results of a search (T-110): 50 of each kind at a time, one kind at a time, more on request for messages and files,
 * with the same filters as the search box (files, mentions of me) and, for messages and files, one team or channel (T-111).
 * Each hit opens where it is.
 */
export default function SearchPage() {
  const { t, i18n } = useTranslation();
  const settings = useSession((s) => s.settings);
  const navigate = useNavigate();
  const [params, setParams] = useSearchParams();
  const query = params.get("q") ?? "";
  const kind = (KINDS as readonly string[]).includes(params.get("kind") ?? "") ? params.get("kind") as Kind : "messages";
  const [text, setText] = useState(query);
  const [results, setResults] = useState<SearchResults | null>(null);
  const search = useRef(0);
  const [searching, setSearching] = useState(false);
  const [failed, setFailed] = useState(false);
  const [onlyFiles, setOnlyFiles] = useState(false);
  const [mentions, setMentions] = useState(false);
  // T-579 (Microsoft Support "What's new in Microsoft Teams", May 2026, read 2026-12-15: search filters by dates and people): who sent it,
  // and from – to which day.
  const [sender, setSender] = useState<{ userId: string; displayName: string } | null>(null);
  const [senderQuery, setSenderQuery] = useState("");
  const senderFound = usePeopleSearch(sender ? "" : senderQuery);
  const [fromDay, setFromDay] = useState("");
  const [toDay, setToDay] = useState("");
  // "team" or "team/channel"; empty for everywhere.
  const [place, setPlace] = useState("");
  // "hide messages about apps and bots" (T-710).
  const [hideApps, setHideApps] = useState(false);
  // The group chat an In: names (T-709), shown in the place list while it is chosen.
  const [chatName, setChatName] = useState("");
  const [teams, setTeams] = useState<Team[]>([]);
  const [more, setMore] = useState(false);
  // File results as a list or a grid (T-690; Microsoft Support "What's new in Microsoft Teams", February 2026, read 2026-12-15: "View file
  // search results in grid view" "for a more visual way to browse results."), kept on this device.
  const [fileLayout, setFileLayoutState] = useState<"list" | "grid">(() => localStorage.getItem("bc.search.files") === "grid" ? "grid" : "list");
  const setFileLayout = (value: "list" | "grid") => {
    setFileLayoutState(value);
    if (value === "grid") localStorage.setItem("bc.search.files", "grid"); else localStorage.removeItem("bc.search.files");
  };
  const placed = kind === "messages" || kind === "files";
  // From:, In:, Sent:, quotation marks and a trailing * in the query (T-685): the words go to the server, the rest sets the filters below.
  const syntax = parseSearchSyntax(query);
  const words = syntax.text;
  useEffect(() => setText(query), [query]);
  useEffect(() => {
    const { from, in: within, sentFrom, sentTo } = parseSearchSyntax(query);
    if (sentFrom && sentTo) { setFromDay(sentFrom); setToDay(sentTo); }
    if (within) {
      const name = within.toLowerCase();
      const team = teams.find((item) => item.name.toLowerCase() === name);
      const channel = teams.flatMap((item) => item.channels.map((c) => ({ team: item.id, id: c.id, name: c.name })))
        .find((c) => c.name.toLowerCase() === name);
      if (channel) setPlace(`${channel.team}/${channel.id}`); else if (team) setPlace(team.id);
      // A group chat by its name (T-709).
      else void api.conversations().then((list) => {
        const chat = list.find((item) => item.type === ConversationType.Group && (item.title ?? "").toLowerCase() === name);
        if (chat) { setChatName(chat.title ?? ""); setPlace(`chat:${chat.id}`); }
      }).catch(() => undefined);
    }
    if (!from) return;
    let live = true;
    void searchApi.search(from, { scope: "people", limit: 1 }).then((found) => {
      const person = found.people[0];
      if (live && person) { setSender({ userId: person.userId, displayName: person.displayName }); setSenderQuery(""); }
    }).catch(() => undefined);
    return () => { live = false; };
  }, [query, teams]);
  useEffect(() => { void api.teams().then(setTeams).catch(() => undefined); }, []);
  const filters = (kind: ServerKind): SearchFilters => {
    const chatId = place.startsWith("chat:") ? place.slice(5) : undefined;
    const [teamId, channelId] = chatId ? [] : place.split("/");
    const dated = kind === "messages";
    return { scope: kind, limit: PAGE, ...(onlyFiles && kind === "messages" ? { hasFile: true } : {}), ...(mentions && kind === "messages" ? { mentionsMe: true } : {}),
      ...(hideApps && kind === "messages" ? { hideApps: true } : {}),
      ...(dated && sender ? { from: sender.userId } : {}),
      ...(dated && fromDay ? { after: fromLocalInput(`${fromDay}T00:00`).toISOString() } : {}),
      ...(dated && toDay ? { before: new Date(readerTime(fromLocalInput(`${toDay}T12:00`), 1, 0).getTime() - 1).toISOString() } : {}),
      ...(placed && teamId ? { teamId } : {}), ...(placed && channelId ? { channelId } : {}), ...(placed && chatId ? { chatId } : {}),
      ...(dated && syntax.subject ? { subject: syntax.subject } : {}) };
  };
  useEffect(() => {
    if (kind === "chats") { setResults(null); return; }
    if (words.length < 2 && !onlyFiles && !mentions && !(placed && place) && !sender && !fromDay && !toDay && !syntax.subject) { setResults(null); return; }
    let live = true;
    setFailed(false);
    // What another search or kind found is not this one's answer (BUG-206): nothing is "not found" before the server says so.
    search.current++;
    setSearching(true);
    setResults(null);
    void searchApi.search(words, filters(kind)).then((found) => { if (live) setResults(found); }).catch(() => { if (live) setFailed(true); })
      .finally(() => { if (live) setSearching(false); });
    return () => { live = false; setSearching(false); };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [words, kind, onlyFiles, mentions, place, sender, fromDay, toDay, syntax.subject, hideApps]);
  const loadMore = () => {
    if (!results?.next || more || kind === "chats") return;
    setMore(true);
    const asked = search.current;
    void searchApi.search(words, { ...filters(kind), cursor: results.next })
      .then((found) => setResults((shown) => shown && asked === search.current ? { ...shown, messages: [...shown.messages, ...found.messages], files: [...shown.files, ...found.files], next: found.next ?? null } : shown))
      .catch(() => setFailed(true)).finally(() => setMore(false));
  };
  const set = (next: { q?: string; kind?: Kind }) => setParams({ q: next.q ?? query, kind: next.kind ?? kind });
  const chat = (c: string, s: number, m: string) => `/chat?c=${c}&s=${s}&m=${m}`;
  const post = (team: string, channel: string, p: string) => `/teams?team=${team}&channel=${channel}&post=${p}`;
  const count = (k: Kind) => k === "chats" ? 0 : results?.[k].length ?? 0;
  return <div className="bc-module bc-search-page">
    <section className="bc-content" aria-label={t("search.results")}>
      <form className="bc-search-page-form" role="search" onSubmit={(e) => { e.preventDefault(); set({ q: text.trim() }); }}>
        <input type="search" aria-label={t("search.label")} value={text} onChange={(e) => setText(e.target.value)} title={t("search.syntaxHint")} />
        <button type="submit">{t("search.go")}</button>
      </form>
      <div className="bc-search-filters" role="tablist" aria-label={t("search.kinds")}>
        {KINDS.map((k) => <button key={k} type="button" role="tab" aria-selected={kind === k} onClick={() => set({ kind: k })}>
          {t(`search.${k}`)}{results && kind === k && k !== "chats" ? ` (${count(k)}${results.next ? "+" : ""})` : ""}</button>)}
      </div>
      {placed && <div className="bc-search-filters" role="group" aria-label={t("search.filters")}>
        {kind === "messages" && <>
          <label><input type="checkbox" checked={onlyFiles} onChange={(e) => setOnlyFiles(e.target.checked)} />{t("search.filter.files")}</label>
          <label><input type="checkbox" checked={mentions} onChange={(e) => setMentions(e.target.checked)} />{t("search.filter.mentions")}</label>
          <label><input type="checkbox" checked={hideApps} onChange={(e) => setHideApps(e.target.checked)} />{t("search.filter.hideApps")}</label>
          {sender ? <span className="bc-search-sender">{t("search.filter.fromPerson", { name: sender.displayName })}
            <button type="button" aria-label={t("search.filter.clearFrom")} onClick={() => { setSender(null); setSenderQuery(""); }}>×</button></span>
            : <label>{t("search.filter.from")}{" "}<input value={senderQuery} onChange={(e) => setSenderQuery(e.target.value)} /></label>}
          {!sender && senderFound.length > 0 && <ul className="bc-meeting-found">{senderFound.map((p) =>
            <li key={p.userId}><button type="button" onClick={() => setSender(p)}><PersonFace userId={p.userId} name={p.displayName} />{p.displayName}</button></li>)}</ul>}
          <label>{t("search.filter.after")}{" "}<input type="date" value={fromDay} max={toDay || undefined} onChange={(e) => setFromDay(e.target.value)} /></label>
          <label>{t("search.filter.before")}{" "}<input type="date" value={toDay} min={fromDay || undefined} onChange={(e) => setToDay(e.target.value)} /></label>
        </>}
        {teams.length > 0 && <label>{t("search.place")}{" "}
          <select value={place} onChange={(e) => setPlace(e.target.value)}>
            <option value="">{t("search.everywhere")}</option>
            {place.startsWith("chat:") && <option value={place}>{chatName}</option>}
            {teams.map((team) => <optgroup key={team.id} label={team.name}>
              <option value={team.id}>{t("search.allOfTeam", { name: team.name })}</option>
              {team.channels.map((channel) => <option key={channel.id} value={`${team.id}/${channel.id}`}>{channel.name}</option>)}
            </optgroup>)}
          </select></label>}
      </div>}
      {kind === "chats" && <GroupChatResults words={words} />}
      {kind === "files" && <div className="bc-search-layout" role="radiogroup" aria-label={t("files.layout")}>
        <button type="button" role="radio" aria-checked={fileLayout === "list"} aria-label={t("files.layoutList")} onClick={() => setFileLayout("list")}>
          <UnorderedListOutlined aria-hidden="true" /></button>
        <button type="button" role="radio" aria-checked={fileLayout === "grid"} aria-label={t("files.layoutGrid")} onClick={() => setFileLayout("grid")}>
          <AppstoreOutlined aria-hidden="true" /></button>
      </div>}
      {failed && <p role="alert">{t("search.failed")}</p>}
      {searching && <p role="status">{t("app.loading")}</p>}
      {results && count(kind) === 0 && <p>{t("search.none")}</p>}
      {results && <ul className={`bc-search-page-list${kind === "files" && fileLayout === "grid" ? " is-grid" : ""}`} role="tabpanel">
        {kind === "messages" && results.messages.map((h) => <li key={h.messageId}><button type="button"
          onClick={() => navigate(h.channelId && h.teamId && h.postId ? post(h.teamId, h.channelId, h.postId) : chat(h.conversationId, h.sequence, h.messageId))}>
          <strong><PersonFace userId={h.senderId} name={h.senderName ?? ""} />{h.senderName}</strong>{h.place && <small> · {h.place}</small>} <small>{formatShortDateTime(new Date(h.sentAt), i18n.language, settings)}</small><span>{h.text}</span></button></li>)}
        {kind === "people" && results.people.map((h) => <li key={h.userId}><button type="button"
          onClick={() => void searchApi.chatWith(h.userId).then((found) => navigate(`/chat?c=${found.id}`))}>
          <strong><PersonFace userId={h.userId} name={h.displayName} />{h.displayName}</strong>{h.email && <small> · {h.email}</small>}</button></li>)}
        {kind === "teams" && results.teams.map((h) => <li key={`${h.teamId}-${h.channelId ?? ""}`}><button type="button"
          onClick={() => navigate(h.channelId ? `/teams?team=${h.teamId}&channel=${h.channelId}` : `/teams?team=${h.teamId}`)}>
          <strong>{h.channelName ?? h.teamName}</strong>{h.channelName && <small> · {h.teamName}</small>}</button></li>)}
        {kind === "files" && results.files.map((h) => <li key={`${h.fileId}-${h.messageId}`}><button type="button"
          onClick={() => navigate(h.channelId && h.teamId ? post(h.teamId, h.channelId, h.conversationId) : chat(h.conversationId, h.sequence, h.messageId))}>
          {fileLayout === "grid" && (h.inline && /^(image|video)\//.test(h.contentType ?? "")
            ? <span className="bc-search-file-icon" aria-hidden="true"><Thumbnail load={thumbnailOf(h.fileId)} /></span>
            : <span className="bc-search-file-icon" aria-hidden="true"><FileOutlined /></span>)}
          <strong>{h.name}</strong>{h.place && <small> · {h.place}</small>}</button></li>)}
      </ul>}
      {results?.next && placed && <button type="button" className="bc-search-more" disabled={more} onClick={loadMore}>{t("search.more")}</button>}
    </section>
  </div>;
}
