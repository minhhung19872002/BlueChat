import { CloseOutlined, SearchOutlined } from "@ant-design/icons";
import { useState, type FormEvent } from "react";
import { useTranslation } from "react-i18next";
import { dateTimeFormat } from "../../dateFormats";
import type { SearchFilters, SearchResults } from "../../api/search";
import { useSession } from "../../store/session";
import { SEARCH_FILE_TYPES } from "../chat/ChatWorkspace";
import { fromLocalInput, readerTime } from "../../format";

type Search = (query: string, filters: SearchFilters) => Promise<SearchResults>;

/** Find in this channel (T-364): words, and optionally only posts by one person, with a file (or a file of one kind), that mention me, or within a day range (dates as
 * yyyy-mm-dd, both days included). The search runs on the server, limited to the channel; a hit opens its post. */
export function ChannelSearchPanel({ teamId, channelId, channelName, people = [], search, onOpenPost, onClose }: {
  teamId: string;
  /** Whose posts the search can be narrowed to (the team's members). */
  people?: { userId: string; displayName: string }[];
  channelId: string;
  channelName: string;
  search: Search;
  onOpenPost: (postId: string) => void;
  onClose: () => void;
}) {
  const { t, i18n } = useTranslation();
  const timeZone = useSession((state) => state.settings.timeZone);
  const [query, setQuery] = useState("");
  const [hasFile, setHasFile] = useState(false);
  const [mentionsMe, setMentionsMe] = useState(false);
  const [sender, setSender] = useState("");
  const [fileType, setFileType] = useState("");
  const [fromDay, setFromDay] = useState("");
  const [toDay, setToDay] = useState("");
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  const [hits, setHits] = useState<SearchResults["messages"] | null>(null);
  const words = query.trim();
  const filtered = hasFile || mentionsMe || Boolean(sender) || Boolean(fileType) || Boolean(fromDay) || Boolean(toDay);
  const badRange = Boolean(fromDay && toDay && fromDay > toDay);
  const canSearch = !busy && !badRange && (words.length >= 2 || (words.length === 0 && filtered));

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (!canSearch) return;
    setBusy(true);
    setFailed(false);
    try {
      const results = await search(words, {
        scope: "messages", teamId, channelId, hasFile, mentionsMe, limit: 50, from: sender || undefined, fileType: fileType || undefined,
        after: fromDay ? fromLocalInput(`${fromDay}T00:00`).toISOString() : undefined,
        before: toDay ? readerTime(fromLocalInput(`${toDay}T12:00`), 1, 0).toISOString() : undefined,
      });
      setHits(results.messages.filter((hit) => hit.channelId === channelId && hit.postId));
    } catch {
      setFailed(true);
      setHits(null);
    } finally {
      setBusy(false);
    }
  }

  const when = (value: string) => dateTimeFormat(i18n.language, { dateStyle: "medium", timeStyle: "short", timeZone: timeZone ?? undefined })
    .format(new Date(value));
  const title = t("teams.findInChannel", { name: channelName });
  return <section className="bc-people-panel bc-team-panel bc-channel-search" aria-label={title}>
    <header><h2>{title}</h2><button type="button" className="bc-chat-more" aria-label={t("people.close")} onClick={onClose}><CloseOutlined aria-hidden="true" /></button></header>
    <form onSubmit={(event) => void submit(event)}>
      <label className="bc-channel-search-words"><SearchOutlined aria-hidden="true" /><span className="bc-teams-sr">{t("teams.findWords")}</span>
        <input value={query} onChange={(event) => setQuery(event.target.value)} placeholder={t("teams.findWords")} maxLength={200} autoFocus /></label>
      <div className="bc-channel-search-filters">
        {people.length > 0 && <label>{t("teams.findSender")}<select value={sender} onChange={(event) => setSender(event.target.value)}>
          <option value="">{t("teams.findAnyone")}</option>
          {[...people].sort((a, b) => a.displayName.localeCompare(b.displayName, i18n.language)).map((person) =>
            <option key={person.userId} value={person.userId}>{person.displayName}</option>)}
        </select></label>}
        <label>{t("chat.searchFileType")}<select value={fileType} onChange={(event) => setFileType(event.target.value)}>
          <option value="">{t("chat.searchAnyFile")}</option>
          {SEARCH_FILE_TYPES.map((type) => <option key={type} value={type}>{t(`chat.searchFileTypes.${type}`)}</option>)}
        </select></label>
        <label className="bc-team-toggle"><input type="checkbox" checked={hasFile} onChange={(event) => setHasFile(event.target.checked)} />{t("teams.findHasFile")}</label>
        <label className="bc-team-toggle"><input type="checkbox" checked={mentionsMe} onChange={(event) => setMentionsMe(event.target.checked)} />{t("teams.findMentionsMe")}</label>
        <label>{t("teams.findFrom")}<input type="date" value={fromDay} onChange={(event) => setFromDay(event.target.value)} /></label>
        <label>{t("teams.findTo")}<input type="date" value={toDay} onChange={(event) => setToDay(event.target.value)} /></label>
      </div>
      {badRange && <p role="alert">{t("teams.findBadRange")}</p>}
      <button type="submit" className="bc-people-primary" disabled={!canSearch}>{t("teams.findSubmit")}</button>
    </form>
    {failed && <p role="alert">{t("teams.findFailed")}</p>}
    {hits && (hits.length === 0 ? <p role="status">{t("teams.findNone")}</p>
      : <ul className="bc-channel-search-hits" aria-label={t("teams.findResults")}>{hits.map((hit) => <li key={hit.messageId}>
        <button type="button" onClick={() => onOpenPost(hit.postId!)}>
          <span><strong>{hit.senderName ?? t("teams.findUnknownSender")}</strong><time dateTime={hit.sentAt}>{when(hit.sentAt)}</time></span>
          <span>{hit.text}</span>
        </button></li>)}</ul>)}
  </section>;
}
