import { SearchOutlined } from "@ant-design/icons";
import { forwardRef, useEffect, useImperativeHandle, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router-dom";
import { Availability } from "../api/presence";
import { searchApi, type SearchResults } from "../api/search";
import { chooseStatus } from "../presence/StatusMenu";

/** The commands of the search box (T-114), as Microsoft lists those that work in the search bar ("Use commands in
 * Microsoft Teams", read 2026-11-30): the status ones, /goto and /chat. */
const COMMANDS = [
  { name: "available", status: Availability.Available }, { name: "away", status: Availability.Away }, { name: "brb", status: Availability.BeRightBack },
  { name: "busy", status: Availability.Busy }, { name: "dnd", status: Availability.DoNotDisturb }, { name: "offline", status: Availability.Offline },
  { name: "goto" }, { name: "chat" },
] as const;

/** "/goto sales" → { command: "goto", rest: "sales" }; null when the text is not a command. */
export function parseCommand(text: string): { command: string; rest: string } | null {
  const match = /^\/(\w*)\s?(.*)$/s.exec(text.trimStart());
  return match ? { command: match[1]!.toLowerCase(), rest: match[2]!.trim() } : null;
}

export interface GlobalSearchHandle { focus: () => void; /** Opens the box with this text typed, such as "/goto ". */ start: (text: string) => void }

const empty: SearchResults = { messages: [], people: [], teams: [], files: [] };

const PERIODS = { any: 0, week: 7, month: 31, year: 365 } as const;
type Period = keyof typeof PERIODS;

/** The search box of the top bar (spec 8.6, Ctrl+E): suggestions of each kind while typing, each opening where it is.
 * Filters narrow to messages with files or mentioning the user, from one person (picked among the people found), and from
 * a recent period (T-111). */
export const GlobalSearch = forwardRef<GlobalSearchHandle>(function GlobalSearch(_, ref) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const input = useRef<HTMLInputElement>(null);
  const [query, setQuery] = useState("");
  const [open, setOpen] = useState(false);
  const [filter, setFilter] = useState<"none" | "files" | "mentions">("none");
  const [sender, setSender] = useState<{ id: string; name: string } | null>(null);
  const [period, setPeriod] = useState<Period>("any");
  const narrowed = filter !== "none" || sender !== null || period !== "any";
  const [results, setResults] = useState<SearchResults>(empty);
  // "/chat": the person picked, the quick message for them, and whether it went (T-114).
  const [quickTo, setQuickTo] = useState<{ userId: string; name: string } | null>(null);
  const [quickText, setQuickText] = useState("");
  const [quickState, setQuickState] = useState<"idle" | "sending" | "sent" | "failed">("idle");
  const sendQuick = async () => {
    if (!quickTo || !quickText.trim()) return;
    setQuickState("sending");
    try {
      const found = await searchApi.chatWith(quickTo.userId);
      await searchApi.quickMessage(found.id, quickText.trim());
      setQuickState("sent");
      setQuickText("");
    } catch { setQuickState("failed"); }
  };
  useImperativeHandle(ref, () => ({
    focus: () => { input.current?.focus(); setOpen(true); },
    start: (text) => { setQuery(text); setOpen(true); input.current?.focus(); },
  }));
  const command = parseCommand(query);
  const known = command ? COMMANDS.find((item) => item.name === command.command) : undefined;
  // /goto and /chat look for what follows them; other commands search nothing.
  const searchText = command ? (known && (known.name === "goto" || known.name === "chat") ? command.rest : "") : query.trim();
  const isCommand = command !== null;
  useEffect(() => { if (known?.name !== "chat") setQuickTo(null); }, [known?.name]);
  useEffect(() => {
    const text = searchText;
    if (isCommand && text.length < 2) { setResults(empty); return; }
    if (text.length < 2 && !narrowed) { setResults(empty); return; }
    let live = true;
    const timer = window.setTimeout(() => {
      // /goto and /chat look for places and people by name: the filters of a search do not narrow them (BUG-108).
      if (isCommand) {
        void searchApi.search(text, {}).then((found) => { if (live) setResults(found); }).catch(() => { if (live) setResults(empty); });
        return;
      }
      const base = filter === "none" ? {} : filter === "files" ? { hasFile: true, scope: "all" as const } : { mentionsMe: true, scope: "messages" as const };
      const extra = {
        ...(sender ? { from: sender.id, scope: "messages" as const } : {}),
        ...(period !== "any" ? { after: new Date(Date.now() - PERIODS[period] * 86_400_000).toISOString() } : {}),
      };
      void searchApi.search(text, { ...base, ...extra })
        .then((found) => { if (live) setResults(found); }).catch(() => { if (live) setResults(empty); });
    }, 250);
    return () => { live = false; window.clearTimeout(timer); };
  }, [isCommand, filter, searchText, sender, period, narrowed]);
  const runStatus = (status: number) => { void chooseStatus(status); setOpen(false); setQuery(""); };
  const go = (path: string) => { setOpen(false); setQuery(""); navigate(path); };
  const chat = (conversationId: string, sequence: number, messageId: string) => `/chat?c=${conversationId}&s=${sequence}&m=${messageId}`;
  const post = (teamId: string, channelId: string, postId: string) => `/teams?team=${teamId}&channel=${channelId}&post=${postId}`;
  const any = results.messages.length + results.people.length + results.teams.length + results.files.length > 0;
  return <div className="bc-search" onKeyDown={(event) => {
    if (event.key === "Escape") { setOpen(false); input.current?.blur(); }
    // Enter shows every result on a page of its own (T-110).
    if (event.key === "Enter" && event.target === input.current && !command && query.trim().length >= 2) go(`/search?q=${encodeURIComponent(query.trim())}`);
  }}>
    <label className="bc-search-box"><SearchOutlined aria-hidden="true" />
      <input ref={input} type="search" aria-label={t("search.label")} placeholder={t("search.placeholder")} value={query}
        onFocus={() => setOpen(true)} onChange={(event) => { setQuery(event.target.value); setOpen(true); }} />
    </label>
    {open && command && <div className="bc-search-results" role="region" aria-label={t("search.commands")}>
      {!known && <ul>{COMMANDS.filter((item) => item.name.startsWith(command.command)).map((item) => <li key={item.name}>
        <button type="button" onClick={() => "status" in item ? runStatus(item.status) : (setQuery(`/${item.name} `), input.current?.focus())}>
          <strong>/{item.name}</strong><span>{t(`search.command.${item.name}`)}</span></button></li>)}</ul>}
      {known && "status" in known && <ul><li><button type="button" onClick={() => runStatus(known.status)}>
        <strong>/{known.name}</strong><span>{t(`search.command.${known.name}`)}</span></button></li></ul>}
      {known?.name === "goto" && <ul>{results.teams.map((hit) => <li key={`${hit.teamId}-${hit.channelId ?? ""}`}>
        <button type="button" onClick={() => go(hit.channelId ? `/teams?team=${hit.teamId}&channel=${hit.channelId}` : `/teams?team=${hit.teamId}`)}>
          <strong>{hit.channelName ?? hit.teamName}</strong>{hit.channelName && <small> · {hit.teamName}</small>}</button></li>)}
        {results.people.map((hit) => <li key={hit.userId}><button type="button" onClick={() => void searchApi.chatWith(hit.userId).then((found) => go(`/chat?c=${found.id}`))}>
          <strong>{hit.displayName}</strong></button></li>)}</ul>}
      {known?.name === "chat" && !quickTo && <ul>{results.people.map((hit) => <li key={hit.userId}>
        <button type="button" onClick={() => { setQuickTo({ userId: hit.userId, name: hit.displayName }); setQuickState("idle"); }}>
          <strong>{hit.displayName}</strong><span>{t("search.command.quickTo")}</span></button></li>)}</ul>}
      {known?.name === "chat" && quickTo && <form className="bc-search-quick" aria-label={t("search.command.quickLabel", { name: quickTo.name })}
        onSubmit={(event) => { event.preventDefault(); void sendQuick(); }}>
        <strong>{quickTo.name}</strong>
        <input aria-label={t("search.command.quickMessage")} placeholder={t("search.command.quickMessage")} value={quickText} maxLength={20000}
          autoFocus onChange={(event) => { setQuickText(event.target.value); if (quickState !== "sending") setQuickState("idle"); }} />
        <button type="submit" className="bc-people-primary" disabled={quickState === "sending" || !quickText.trim()}>{t("search.command.quickSend")}</button>
        <button type="button" onClick={() => void searchApi.chatWith(quickTo.userId).then((found) => go(`/chat?c=${found.id}`))}>{t("search.command.chatWith")}</button>
        {quickState === "sent" && <p role="status">{t("search.command.quickSent", { name: quickTo.name })}</p>}
        {quickState === "failed" && <p role="alert">{t("search.command.quickFailed")}</p>}
      </form>}
    </div>}
    {open && !command && (query.trim().length >= 2 || narrowed) && <div className="bc-search-results" role="region" aria-label={t("search.results")}>
      <div className="bc-search-filters" role="group" aria-label={t("search.filters")}>
        {(["none", "files", "mentions"] as const).map((value) => <button key={value} type="button" aria-pressed={filter === value}
          onClick={() => setFilter(value)}>{t(`search.filter.${value}`)}</button>)}
        <select aria-label={t("search.period")} value={period} onChange={(event) => setPeriod(event.target.value as Period)}>
          {(Object.keys(PERIODS) as Period[]).map((value) => <option key={value} value={value}>{t(`search.periods.${value}`)}</option>)}
        </select>
        {sender && <button type="button" aria-pressed="true" aria-label={t("search.fromClear", { name: sender.name })} onClick={() => setSender(null)}>
          {t("search.from", { name: sender.name })} ×</button>}
      </div>
      {!any && <p className="bc-search-empty">{t("search.none")}</p>}
      {query.trim().length >= 2 && <button type="button" className="bc-search-all" onClick={() => go(`/search?q=${encodeURIComponent(query.trim())}`)}>
        {t("search.seeAll")}</button>}
      {results.messages.length > 0 && <section><h3>{t("search.messages")}</h3><ul>{results.messages.map((hit) => <li key={hit.messageId}>
        <button type="button" onClick={() => go(hit.channelId && hit.teamId && hit.postId ? post(hit.teamId, hit.channelId, hit.postId) : chat(hit.conversationId, hit.sequence, hit.messageId))}>
          <strong>{hit.senderName}</strong>{hit.place && <small> · {hit.place}</small>}<span>{hit.text}</span></button></li>)}</ul></section>}
      {results.people.length > 0 && <section><h3>{t("search.people")}</h3><ul>{results.people.map((hit) => <li key={hit.userId}>
        <button type="button" onClick={() => void searchApi.chatWith(hit.userId).then((found) => go(`/chat?c=${found.id}`))}>
          <strong>{hit.displayName}</strong>{hit.email && <small> · {hit.email}</small>}</button>
        <button type="button" className="bc-search-from" aria-label={t("search.messagesFrom", { name: hit.displayName })}
          onClick={() => { setSender({ id: hit.userId, name: hit.displayName }); setQuery(""); input.current?.focus(); }}>{t("search.fromShort")}</button></li>)}</ul></section>}
      {results.teams.length > 0 && <section><h3>{t("search.teams")}</h3><ul>{results.teams.map((hit) => <li key={`${hit.teamId}-${hit.channelId ?? ""}`}>
        <button type="button" onClick={() => go(hit.channelId ? `/teams?team=${hit.teamId}&channel=${hit.channelId}` : `/teams?team=${hit.teamId}`)}>
          <strong>{hit.channelName ?? hit.teamName}</strong>{hit.channelName && <small> · {hit.teamName}</small>}</button></li>)}</ul></section>}
      {results.files.length > 0 && <section><h3>{t("search.files")}</h3><ul>{results.files.map((hit) => <li key={`${hit.fileId}-${hit.messageId}`}>
        <button type="button" onClick={() => go(hit.channelId && hit.teamId ? post(hit.teamId, hit.channelId, hit.conversationId) : chat(hit.conversationId, hit.sequence, hit.messageId))}>
          <strong>{hit.name}</strong>{hit.place && <small> · {hit.place}</small>}</button></li>)}</ul></section>}
    </div>}
  </div>;
});
