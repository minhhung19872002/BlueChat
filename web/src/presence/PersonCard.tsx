import { CopyOutlined, MessageOutlined, PhoneOutlined, VideoCameraOutlined } from "@ant-design/icons";
import { createContext, useContext, useEffect, useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import type { Person } from "../api/types";
import { useSession } from "../store/session";
import { PresenceDot, availabilityName } from "./PresenceDot";
import { usePresence } from "./presenceStore";
import "./presence.css";

/** What a profile card can do; the page that shows names provides it. */
export interface PersonCardActions {
  load: (userId: string) => Promise<Person>;
  chat: (userId: string) => void;
  call: (userId: string, video: boolean) => void;
}

const Context = createContext<((userId: string, name: string) => void) | null>(null);

/**
 * A person's profile card (T-344, spec 8.5): their name, availability and status note, out-of-office note, email; chat, call or video call
 * them, copy the email. Opened by clicking a person's name; Escape or the close button closes it.
 */
export function PersonCardProvider({ actions, children }: { actions: PersonCardActions; children: ReactNode }) {
  const [shown, setShown] = useState<{ userId: string; name: string } | null>(null);
  return <Context.Provider value={(userId, name) => setShown({ userId, name })}>
    {children}
    {shown && <PersonCard key={shown.userId} userId={shown.userId} name={shown.name} actions={actions} onClose={() => setShown(null)} />}
  </Context.Provider>;
}

/** Opens a person's card, or null where no page provides cards (mentions in messages use it, T-344). */
export function usePersonCardOpener(): ((userId: string, name: string) => void) | null {
  const open = useContext(Context);
  const me = useSession((state) => state.me?.userId);
  return open ? (userId, name) => { if (userId !== me) open(userId, name); } : null;
}

/** A person's name that opens their card when a provider is there (plain text otherwise). */
export function PersonName({ userId, name }: { userId?: string | null; name: string }) {
  const { t } = useTranslation();
  const open = useContext(Context);
  const me = useSession((state) => state.me?.userId);
  if (!open || !userId || userId === me) return <strong>{name}</strong>;
  return <button type="button" className="bc-person-name" aria-haspopup="dialog" aria-label={t("person.open", { name })}
    onClick={() => open(userId, name)}><strong>{name}</strong></button>;
}

export function PersonCard({ userId, name, actions, onClose }: { userId: string; name: string; actions: PersonCardActions; onClose: () => void }) {
  const { t } = useTranslation();
  const presence = usePresence(userId);
  const [person, setPerson] = useState<Person | null>(null);
  const [copied, setCopied] = useState(false);
  useEffect(() => {
    let live = true;
    void actions.load(userId).then((found) => { if (live) setPerson(found); }).catch(() => undefined);
    return () => { live = false; };
  }, [actions, userId]);
  const shownName = person?.displayName ?? name;
  const initials = shownName.split(/\s+/).filter(Boolean).slice(0, 2).map((part) => part[0]!.toLocaleUpperCase()).join("");
  const copy = async () => {
    if (!person?.email) return;
    await navigator.clipboard?.writeText(person.email).catch(() => undefined);
    setCopied(true);
  };
  return <div className="bc-person-card" role="dialog" aria-label={t("person.card", { name: shownName })}
    onKeyDown={(event) => { if (event.key === "Escape") { event.stopPropagation(); onClose(); } }}>
    <header>
      <span className="bc-presence-anchor"><span className="bc-person-initials" aria-hidden="true">{initials}</span><PresenceDot userId={userId} /></span>
      <div>
        <h2>{shownName}</h2>
        {person?.isGuest && <small>{t("person.guest")}</small>}
        {presence && <p>{t(`presence.${availabilityName(presence.availability)}`)}</p>}
      </div>
      <button type="button" className="bc-person-close" aria-label={t("person.close")} onClick={onClose} autoFocus>×</button>
    </header>
    {presence?.message && <p className="bc-person-note">{presence.message}</p>}
    {presence?.outOfOffice && <p className="bc-person-note">{t("presence.outOfOffice")}{presence.outOfOfficeMessage ? `: ${presence.outOfOfficeMessage}` : ""}</p>}
    {person?.email && <p className="bc-person-email"><a href={`mailto:${person.email}`}>{person.email}</a>
      <button type="button" aria-label={t("person.copyEmail")} onClick={() => void copy()}><CopyOutlined aria-hidden="true" /></button>
      {copied && <span role="status">{t("person.copied")}</span>}</p>}
    <div className="bc-person-actions">
      <button type="button" onClick={() => { actions.chat(userId); onClose(); }}><MessageOutlined aria-hidden="true" /> {t("person.chat")}</button>
      <button type="button" onClick={() => { actions.call(userId, false); onClose(); }}><PhoneOutlined aria-hidden="true" /> {t("person.call")}</button>
      <button type="button" onClick={() => { actions.call(userId, true); onClose(); }}><VideoCameraOutlined aria-hidden="true" /> {t("person.videoCall")}</button>
    </div>
  </div>;
}
