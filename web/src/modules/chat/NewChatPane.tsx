import { CloseOutlined, MessageOutlined } from "@ant-design/icons";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/errors";
import type { FileHit, Person } from "../../api/types";
import { ChatComposer, type ComposedMessage } from "./ChatComposer";
import { PeoplePicker, type TagChoice } from "./ChatPeople";
import { heldFiles } from "./heldFiles";
import { isOutsider, keepNewChat, keptNewChat, NEW_CHAT, type Typed } from "./newChat";

/**
 * "New chat" in one step (T-993): the To field and the message box together. Microsoft: "Enter the name of the person you want to chat
 * with in the To field", write and send (support.microsoft.com "Chat with others in Microsoft Teams", read 2026-12-26). The chat is made
 * with its first message; people who already have a chat get that one.
 */
export function NewChatPane({ search, searchTags, findExisting, onOpen, onStart, onClose, allowOutside = false, bots = [], onBot, loadCloudFiles }: {
  search: (query: string) => Promise<Person[]>;
  searchTags?: (query: string) => Promise<TagChoice[]>;
  /** The chat these people already have, if any. */
  findExisting: (people: Person[], title: string) => Promise<{ id: string; title: string } | null>;
  /** Goes to a chat that exists, taking what is typed along. */
  onOpen: (id: string, typed: Typed) => Promise<void>;
  /** Makes the chat, unless they have one, and sends its first message. */
  onStart: (people: Person[], title: string, message: ComposedMessage) => Promise<void>;
  onClose: () => void;
  /** Full addresses of people of other organisations are accepted; the organisation's settings decide when it is sent (D88). */
  allowOutside?: boolean;
  /** The organisation's bots a person may chat with (D91). */
  bots?: { id: string; name: string; description: string | null }[];
  onBot?: (botId: string) => Promise<void>;
  loadCloudFiles?: () => Promise<FileHit[]>;
}) {
  const { t } = useTranslation();
  const [start] = useState(keptNewChat);
  const [people, setPeople] = useState(start.people);
  const [title, setTitle] = useState(start.title);
  const [existing, setExisting] = useState<{ id: string; title: string } | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [focus, setFocus] = useState(0);
  const typed = useRef(start.typed);
  const unpicked = useRef("");
  const root = useRef<HTMLElement>(null);
  const leaving = useRef(false);
  const outside = people.filter(isOutsider);
  const group = people.length > 1;

  useEffect(() => {
    setProblem(null);
    keepNewChat({ people, title });
  }, [people, title]);
  useEffect(() => {
    let live = true;
    setExisting(null);
    void findExisting(people, title).then((found) => { if (live) setExisting(found); }).catch(() => undefined);
    return () => { live = false; };
  }, [findExisting, people, title]);

  /** One thing at a time: while the server answers, nothing here takes another key or click, so no second chat is made (BUG-183). */
  const busy = () => { if (leaving.current) throw new Error("busy"); };
  const alone = async (work: () => Promise<void>) => {
    leaving.current = true;
    root.current?.toggleAttribute("inert", true);
    setProblem(null);
    try { await work(); }
    finally {
      leaving.current = false;
      root.current?.toggleAttribute("inert", false);
    }
  };
  const failed = (failure: unknown) => setProblem(failure instanceof ApiError && failure.title ? failure.title : t("people.failed"));
  const open = () => { if (existing && !leaving.current) void alone(() => onOpen(existing.id, typed.current)).catch(failed); };
  const toField = () => root.current?.querySelector<HTMLElement>(".bc-new-chat-to input")?.focus();

  /** Why it cannot be sent yet; said here, with what was written left alone. */
  const ready = () => {
    const inside = people.length - outside.length;
    const why = unpicked.current ? "people.toUnpicked" : people.length === 0 ? "people.toMissing"
      : outside.length > 0 && group && inside < 2 ? "people.outsideGroup"
      : outside.length > 0 && heldFiles(NEW_CHAT).files.length + heldFiles(NEW_CHAT).cloud.length > 0 ? "people.outsideFiles" : null;
    if (!why) return true;
    setProblem(t(why));
    if (why !== "people.outsideFiles") toField();
    return false;
  };

  return (
    <section ref={root} className="bc-new-chat" aria-label={t("people.newChat")}>
      <header><h2>{t("people.newChat")}</h2><button type="button" className="bc-chat-more" aria-label={t("people.close")} onClick={onClose}><CloseOutlined aria-hidden="true" /></button></header>
      <div className="bc-new-chat-to">
        <span aria-hidden="true">{t("people.to")}</span>
        <PeoplePicker label={t("people.to")} placeholder={t(allowOutside ? "people.toPlaceholderOutside" : "people.searchPlaceholder")} search={search} searchTags={searchTags}
          outside={allowOutside} chosen={people} onChange={setPeople} autoFocus onQuery={(query) => { unpicked.current = query; }}
          onDone={() => { if (existing) open(); else setFocus((n) => n + 1); }} />
      </div>
      {group && <input className="bc-new-chat-name" aria-label={t("people.groupName")} placeholder={t("people.groupNameOptional")} value={title} maxLength={200} onChange={(event) => setTitle(event.target.value)}
        onKeyDown={(event) => { if (event.key === "Enter" && !event.nativeEvent.isComposing) { event.preventDefault(); setFocus((n) => n + 1); } }} />}
      <div className="bc-new-chat-body">
        {existing ? <p role="status">{t(group ? "people.haveGroup" : "people.haveChat", { title: existing.title })} <button type="button" className="bc-chat-action" onClick={open}>{t("people.openChat")}</button></p>
          : <div className="bc-chat-intro"><span className="bc-chat-intro-icon"><MessageOutlined aria-hidden="true" /></span><p>{t(group ? "people.startGroup" : "people.startHint")}</p></div>}
        {people.length === 0 && onBot && bots.length > 0 && <section className="bc-people-bots" aria-label={t("bots.title")}>
          <h3>{t("bots.title")}</h3>
          <ul>{bots.map((bot) => <li key={bot.id}>
            <button type="button" onClick={() => void alone(() => onBot(bot.id)).catch(failed)}>{t("bots.chatWith", { name: bot.name })}</button>{bot.description && <span> · {bot.description}</span>}
          </li>)}</ul>
        </section>}
      </div>
      {problem && <p className="bc-composer-error bc-new-chat-problem" role="alert">{problem}</p>}
      {/* Going to the message box of people who have a chat is going to that chat. */}
      <div onFocus={(event) => { if (existing && event.target.matches("[contenteditable=true], textarea")) open(); }}>
        <ChatComposer chatId={NEW_CHAT} initialHtml={start.typed.html} initialImportance={start.typed.importance} importanceEnabled focusSignal={focus} loadCloudFiles={loadCloudFiles}
          mentionItems={people.filter((person) => !isOutsider(person)).map((person) => ({ id: person.userId, label: person.displayName }))} canSend={ready}
          onText={(html, text, importance) => { typed.current = { html, text, importance }; keepNewChat({ typed: typed.current }); }}
          onSend={async (message) => {
            try { busy(); await alone(() => onStart(people, title.trim(), message)); }
            catch (failure) { setFocus((n) => n + 1); throw failure; }
          }} />
      </div>
    </section>
  );
}
