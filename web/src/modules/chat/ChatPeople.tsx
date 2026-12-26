import { CloseOutlined, UserAddOutlined } from "@ant-design/icons";
import { PersonName } from "../../presence/PersonCard";
import { PersonFace } from "../../presence/PersonPhoto";
import { useEffect, useId, useRef, useState, type KeyboardEvent, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { EmojiPicker } from "./EmojiPicker";
import { emojiImage, illustrationImage } from "./emojiImage";
import { BuiltInAvatar, TEAM_AVATARS } from "../teams/TeamAvatar";
import "../teams/TeamsWorkspace.css";
import { palettes } from "../../theme/tokens";
import { ApiError } from "../../api/client";
import type { Person } from "../../api/types";
import { TrustBadge, type TrustKind } from "./TrustBadge";
import { useSession } from "../../store/session";
import { isAddress, outsider } from "./newChat";

/** A tag of one of the person's teams, offered where people are chosen (T-036): picking it adds everyone in it. */
/** A team's tag (T-036) or, with `group`, a directory group (T-635): picking it adds its people. */
export interface TagChoice { id: string; name: string; place: string; people: Person[]; group?: boolean }

/** "Users can add up to 250 members to their recipient list" (T-635). */
export const MAX_RECIPIENTS = 250;

/** Finds people (and, with `searchTags`, tags) with a short pause after typing; shows the chosen ones as removable chips. */
export function PeoplePicker({ search, searchTags, chosen, onChange, exclude = [], autoFocus = false, onDone, label, placeholder, outside = false, onQuery }: {
  search: (query: string) => Promise<Person[]>;
  searchTags?: (query: string) => Promise<TagChoice[]>;
  chosen: Person[];
  onChange: (people: Person[]) => void;
  exclude?: string[];
  /** The cursor is in the field at once, to type a name straight away (T-935). */
  autoFocus?: boolean;
  /** Enter in the empty field once someone is chosen. */
  onDone?: () => void;
  /** The field's name and hint, where they are not "Find people". */
  label?: string;
  placeholder?: string;
  /** A full e-mail address nobody here has is offered as someone of another organisation (T-993). */
  outside?: boolean;
  /** What is typed and not picked yet. */
  onQuery?: (query: string) => void;
}) {
  const { t } = useTranslation();
  const [query, setQuery] = useState("");
  const [found, setFound] = useState<Person[]>([]);
  const [tags, setTags] = useState<TagChoice[]>([]);
  const [at, setAt] = useState(0);
  // What the list answers: Enter never picks from the list of an earlier name.
  const [foundFor, setFoundFor] = useState("");
  const field = useRef<HTMLInputElement>(null);
  const listId = useId();
  const tell = useRef(onQuery);
  tell.current = onQuery;
  useEffect(() => tell.current?.(query.trim()), [query]);
  useEffect(() => {
    const text = query.trim();
    setAt(0);
    if (!text) { setFound([]); setTags([]); return; }
    let live = true;
    const timer = window.setTimeout(() => {
      void search(text).then((people) => { if (live) { setFound(people); setFoundFor(text); } }).catch(() => { if (live) { setFound([]); setFoundFor(text); } });
      if (searchTags) void searchTags(text).then((list) => { if (live) setTags(list); }).catch(() => { if (live) setTags([]); });
    }, 250);
    return () => { live = false; window.clearTimeout(timer); };
  }, [query, search, searchTags]);
  const hidden = new Set([...exclude, ...chosen.map((person) => person.userId)]);
  // The one picked leaves the list with its button: the cursor goes back to the field, for the next name.
  const clear = () => { setQuery(""); setFound([]); setTags([]); field.current?.focus(); };
  // Microsoft: type the tag's name and pick it, and everyone in the tag is added to the To: field.
  const addTag = (tag: TagChoice) => {
    const added = tag.people.filter((person) => !hidden.has(person.userId));
    const unique = added.filter((person, index) => added.findIndex((other) => other.userId === person.userId) === index);
    onChange([...chosen, ...unique].slice(0, Math.max(chosen.length, MAX_RECIPIENTS)));
    clear();
  };
  const usefulTags = tags.filter((tag) => tag.people.some((person) => !hidden.has(person.userId)));
  const offered = found.filter((person) => !hidden.has(person.userId));
  // Once the search has answered: a colleague is picked as themselves, not by their address.
  const address = query.trim();
  const asOutside = outside && isAddress(address) && foundFor === address && !hidden.has(outsider(address).userId)
    && !found.some((person) => person.email?.toLowerCase() === address.toLowerCase()) ? outsider(address) : null;
  const add = (person: Person) => () => { onChange([...chosen, person]); clear(); };
  const choices = [...usefulTags.map((tag) => () => addTag(tag)), ...offered.map(add), ...(asOutside ? [add(asOutside)] : [])];
  const here = Math.min(at, choices.length - 1);
  // By keyboard alone (T-935): the arrows move over what was found, Enter picks it; in the empty field Enter goes on, Backspace takes the last one off.
  const onKey = (event: KeyboardEvent) => {
    if (event.nativeEvent.isComposing) return;
    if ((event.key === "ArrowDown" || event.key === "ArrowUp") && choices.length > 0) {
      event.preventDefault();
      setAt((here + (event.key === "ArrowDown" ? 1 : choices.length - 1)) % choices.length);
    } else if (event.key === "Enter" && query.trim()) {
      event.preventDefault();
      if (foundFor === query.trim()) choices[here]?.();
    } else if (event.key === "Enter" && chosen.length > 0 && onDone) {
      event.preventDefault();
      onDone();
    } else if (event.key === "Backspace" && query === "" && chosen.length > 0) {
      onChange(chosen.slice(0, -1));
    }
  };
  return (
    <div className="bc-people-picker">
      {chosen.length > 0 && <ul className="bc-people-chips" aria-label={t("people.chosen")}>
        {chosen.map((person) => <li key={person.userId}>{person.displayName}
          <button type="button" aria-label={t("people.remove", { name: person.displayName })} onClick={() => onChange(chosen.filter((item) => item.userId !== person.userId))}><CloseOutlined aria-hidden="true" /></button>
        </li>)}
      </ul>}
      <input ref={field} autoFocus={autoFocus} autoComplete="off" aria-label={label ?? t("people.search")} placeholder={placeholder ?? t("people.searchPlaceholder")} value={query}
        aria-controls={choices.length > 0 ? listId : undefined} aria-activedescendant={here >= 0 ? `${listId}-${here}` : undefined}
        onChange={(event) => setQuery(event.target.value)} onKeyDown={onKey} />
      {choices.length > 0 && <ul id={listId} className="bc-people-results" role="listbox" aria-label={t("people.results")}>
        {usefulTags.map((tag, index) => <li key={`tag:${tag.id}`} id={`${listId}-${index}`} role="option" aria-selected={index === here}>
          <button type="button" onClick={choices[index]}>
            <strong>{t(tag.group ? "people.directoryGroup" : "people.tag", { name: tag.name })}</strong>
            <span>{tag.group ? t("people.groupPeople", { count: tag.people.length }) : t("people.tagPeople", { count: tag.people.length, place: tag.place })}</span>
          </button>
        </li>)}
        {offered.map((person, index) => <li key={person.userId} id={`${listId}-${usefulTags.length + index}`} role="option" aria-selected={usefulTags.length + index === here}>
          <button type="button" onClick={choices[usefulTags.length + index]}>
            <strong><PersonFace userId={person.userId} name={person.displayName} />{person.displayName}</strong>{person.email && <span>{person.email}</span>}
          </button>
        </li>)}
        {asOutside && <li id={`${listId}-${choices.length - 1}`} role="option" aria-selected={here === choices.length - 1}>
          <button type="button" onClick={choices[choices.length - 1]}><strong>{asOutside.displayName}</strong><span>{t("people.outside")}</span></button>
        </li>}
      </ul>}
    </div>
  );
}

export interface MemberView { userId: string; displayName: string; self: boolean;
  /** How the person relates to the organisation, when they are not one of its own (T-329). */
  trust?: TrustKind }

/** Members of a group chat: add people with a history choice, remove someone, rename, leave. */
export function MembersPanel({ title, members, search, onAdd, onAddExternal, onRemove, onRename, onLeave, onClose, onImage, joinLink }: {
  title: string;
  /** The chat's join link setting (T-642). */
  joinLink?: ReactNode;
  /** Sets the group chat image from a picture file (PNG, JPEG, GIF or WebP up to 4 MB); null removes it. */
  onImage?: (file: File | null) => Promise<void>;
  members: MemberView[];
  search: (query: string) => Promise<Person[]>;
  onAdd: (people: Person[], history: "none" | "days" | "all", days: number | null) => Promise<void>;
  /** Adds a person of another organisation by e-mail address; absent where that is not offered. */
  onAddExternal?: (address: string) => Promise<void>;
  /** Absent when the messaging policy does not let the person remove people (BUG-097). */
  onRemove?: (userId: string) => Promise<void>;
  onRename: (title: string) => Promise<void>;
  /** Leaves; with removeHistory the chat also leaves my list and search (T-588). */
  onLeave: (removeHistory: boolean) => Promise<void>;
  onClose: () => void;
}) {
  const [choosingEmoji, setChoosingEmoji] = useState(false);
  const [choosingIllustration, setChoosingIllustration] = useState(false);
  const { t } = useTranslation();
  const [adding, setAdding] = useState<Person[]>([]);
  const [history, setHistory] = useState<"none" | "days" | "all">("all");
  const [days, setDays] = useState(7);
  const [name, setName] = useState(title);
  const [address, setAddress] = useState("");
  const [error, setError] = useState<string | null>(null);
  // Leaving asks first, with the choice to remove the chat's history from my lists (T-588).
  const [leaving, setLeaving] = useState(false);
  const [removeHistory, setRemoveHistory] = useState(false);
  // Deleting chats for myself, as my messaging policy says (T-629).
  const deleteChat = useSession((s) => s.me?.deleteChat) !== false;
  const run = async (action: () => Promise<void>, failure: string) => {
    setError(null);
    // The server's own message (for example "your organisation's policy does not allow this") is the most useful.
    try { await action(); } catch (problem) { setError(problem instanceof ApiError ? problem.title : t(failure)); }
  };
  return (
    <section className="bc-people-panel" aria-label={t("people.members")}>
      <header><h2>{t("people.members")}</h2><button type="button" className="bc-chat-more" aria-label={t("people.close")} onClick={onClose}><CloseOutlined aria-hidden="true" /></button></header>
      <div className="bc-people-row">
        <input aria-label={t("people.groupName")} placeholder={t("people.groupNameOptional")} value={name} maxLength={200} onChange={(event) => setName(event.target.value)} />
        <button type="button" className="bc-chat-action" disabled={name.trim() === title} onClick={() => void run(() => onRename(name.trim()), "people.renameFailed")}>{t(title && !name.trim() ? "people.removeName" : "people.rename")}</button>
      </div>
      {onImage && <div className="bc-people-row">
        <label className="bc-chat-action">{t("people.image")}
          <input type="file" accept="image/png,image/jpeg,image/gif,image/webp" className="bc-visually-hidden"
            onChange={(event) => { const file = event.currentTarget.files?.[0]; event.currentTarget.value = ""; if (file) void run(() => onImage(file), "people.imageFailed"); }} />
        </label>
        <button type="button" className="bc-chat-action" aria-expanded={choosingEmoji} onClick={() => setChoosingEmoji((open) => !open)}>{t("people.imageEmoji")}</button>
        <button type="button" className="bc-chat-action" aria-expanded={choosingIllustration} onClick={() => setChoosingIllustration((open) => !open)}>{t("people.imageIllustration")}</button>
        <button type="button" className="bc-chat-action" onClick={() => void run(() => onImage(null), "people.imageFailed")}>{t("people.imageRemove")}</button>
      </div>}
      {onImage && choosingIllustration && <div className="bc-team-avatar-choices" role="group" aria-label={t("people.imageIllustration")}>
        {TEAM_AVATARS.map((_, index) => <button key={index} type="button" aria-label={t("people.illustration", { number: index + 1 })} onClick={(event) => {
          const svg = event.currentTarget.querySelector("svg");
          setChoosingIllustration(false);
          if (svg) void run(async () => onImage(await illustrationImage(index + 1, svg)), "people.imageFailed");
        }}><BuiltInAvatar number={index + 1} /></button>)}
      </div>}
      {onImage && choosingEmoji && <EmojiPicker label={t("people.imageEmoji")} onClose={() => setChoosingEmoji(false)} onPick={(emoji) => {
        setChoosingEmoji(false);
        // One fixed light background: the picture is shared by everyone in the group, whatever theme each person uses.
        void run(async () => onImage(await emojiImage(emoji, palettes.light.surfaceRaised)), "people.imageFailed");
      }} />}
      {joinLink}
      <ul className="bc-people-members">
        {members.map((member) => <li key={member.userId}><span><PersonFace userId={member.userId} name={member.displayName} />{member.self ? member.displayName : <PersonName userId={member.userId} name={member.displayName} />}{member.trust && <> <TrustBadge kind={member.trust} /></>}</span>
          {!member.self && onRemove && <button type="button" className="bc-chat-action" onClick={() => void run(() => onRemove(member.userId), "people.removeFailed")}>{t("people.removeMember")}</button>}
        </li>)}
      </ul>
      <h3><UserAddOutlined aria-hidden="true" /> {t("people.add")}</h3>
      <PeoplePicker search={search} chosen={adding} onChange={setAdding} exclude={members.map((member) => member.userId)} />
      <fieldset className="bc-people-history">
        <legend>{t("people.history")}</legend>
        <label><input type="radio" name="history" checked={history === "none"} onChange={() => setHistory("none")} /> {t("people.historyNone")}</label>
        <label><input type="radio" name="history" checked={history === "days"} onChange={() => setHistory("days")} /> {t("people.historyDays")}
          <input type="number" min={1} max={365} aria-label={t("people.days")} value={days} disabled={history !== "days"} onChange={(event) => setDays(Number(event.target.value))} /></label>
        <label><input type="radio" name="history" checked={history === "all"} onChange={() => setHistory("all")} /> {t("people.historyAll")}</label>
      </fieldset>
      <button type="button" className="bc-people-primary" disabled={adding.length === 0}
        onClick={() => void run(async () => { await onAdd(adding, history, history === "days" ? days : null); setAdding([]); }, "people.addFailed")}>{t("people.addButton")}</button>
      {onAddExternal && <div className="bc-people-row">
        <input type="email" aria-label={t("people.externalAddress")} placeholder={t("people.externalAddress")} value={address} maxLength={320}
          onChange={(event) => setAddress(event.target.value)} />
        <button type="button" className="bc-chat-action" disabled={!address.trim()}
          onClick={() => void run(async () => { await onAddExternal(address.trim()); setAddress(""); }, "people.addFailed")}>{t("people.addExternal")}</button>
      </div>}
      {error && <p className="bc-composer-error" role="alert">{error}</p>}
      {leaving ? <div className="bc-people-leave-confirm" role="group" aria-label={t("people.leave")}>
        {deleteChat && <label><input type="checkbox" checked={removeHistory} onChange={(event) => setRemoveHistory(event.target.checked)} />{t("people.leaveRemoveHistory")}</label>}
        <button type="button" className="bc-chat-action bc-people-leave" onClick={() => void run(() => onLeave(removeHistory), "people.leaveFailed")}>{t("people.leaveConfirm")}</button>
        <button type="button" className="bc-chat-action" onClick={() => { setLeaving(false); setRemoveHistory(false); }}>{t("people.leaveCancel")}</button>
      </div>
        : <button type="button" className="bc-chat-action bc-people-leave" onClick={() => setLeaving(true)}>{t("people.leave")}</button>}
    </section>
  );
}
