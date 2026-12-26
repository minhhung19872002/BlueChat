import { useQuery } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router-dom";
import { api } from "../../api/client";
import { ConversationType } from "../../api/types";
import { PersonFace } from "../../presence/PersonPhoto";
import { foldText } from "../chat/searchHighlight";
import { usePeopleSearch } from "../calls/peopleSearch";

/**
 * Group chats among the search results (T-686; Microsoft Support "Search for messages and more in Microsoft Teams", read 2026-12-15:
 * "Select the Group chats filter at the top to narrow your search." / "you can also use the Person filter to narrow results by
 * participant."): the person's own group and meeting chats whose name has the words, or, with a person chosen, those that person is in.
 */
export function GroupChatResults({ words }: { words: string }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [person, setPerson] = useState<{ userId: string; displayName: string } | null>(null);
  const [personQuery, setPersonQuery] = useState("");
  const found = usePeopleSearch(person ? "" : personQuery);
  const chats = useQuery({ queryKey: ["chats"], queryFn: api.conversations });
  const wanted = foldText(words.trim());
  const named = (chats.data ?? []).filter((chat) => (chat.type === ConversationType.Group || chat.type === ConversationType.Meeting)
    && (wanted === "" || foldText(chat.title ?? "").includes(wanted)));
  // With a person chosen, only the chats they are in: each candidate's members, asked once per chat.
  const [withPerson, setWithPerson] = useState<Set<string> | null>(null);
  const candidates = named.map((chat) => chat.id).join(",");
  useEffect(() => {
    setWithPerson(null);
    if (!person || candidates === "") return;
    let live = true;
    void Promise.all(candidates.split(",").map((id) => api.members(id).then((members) => members.some((m) => m.userId === person.userId) ? id : null)
      .catch(() => null))).then((ids) => { if (live) setWithPerson(new Set(ids.filter((id): id is string => id !== null))); });
    return () => { live = false; };
  }, [person, candidates]);
  const shown = person ? named.filter((chat) => withPerson?.has(chat.id)) : wanted === "" ? [] : named;
  const waiting = chats.isLoading || (person !== null && candidates !== "" && withPerson === null);
  return <>
    <div className="bc-search-filters" role="group" aria-label={t("search.filters")}>
      {person ? <span className="bc-search-sender">{t("search.withPerson", { name: person.displayName })}
        <button type="button" aria-label={t("search.withPersonClear", { name: person.displayName })} onClick={() => { setPerson(null); setPersonQuery(""); }}>×</button></span>
        : <label>{t("search.person")}{" "}<input value={personQuery} onChange={(e) => setPersonQuery(e.target.value)} /></label>}
      {!person && found.length > 0 && <ul className="bc-meeting-found">{found.map((p) =>
        <li key={p.userId}><button type="button" onClick={() => setPerson(p)}><PersonFace userId={p.userId} name={p.displayName} />{p.displayName}</button></li>)}</ul>}
    </div>
    {waiting && <p>{t("app.loading")}</p>}
    {!waiting && (wanted !== "" || person) && shown.length === 0 && <p>{t("search.none")}</p>}
    {shown.length > 0 && <ul className="bc-search-page-list" role="tabpanel">
      {shown.map((chat) => <li key={chat.id}><button type="button" onClick={() => navigate(`/chat?c=${chat.id}`)}>
        <strong>{chat.title ?? t("chat.conversation")}</strong></button></li>)}
    </ul>}
  </>;
}
