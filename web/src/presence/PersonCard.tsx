import { CopyOutlined, MessageOutlined, PhoneOutlined, VideoCameraOutlined } from "@ant-design/icons";
import { setAvailabilityAlert, useAvailabilityAlert } from "../notify/AvailabilityAlerts";
import { createContext, useContext, useEffect, useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import type { OrgPerson, PersonProfile } from "../api/types";
import { useSession } from "../store/session";
import { PresenceDot, availabilityName } from "./PresenceDot";
import { usePresence } from "./presenceStore";
import { workLocationLabelKey } from "./StatusMenu";
import "./presence.css";

/** What a profile card can do; the page that shows names provides it. */
export interface PersonCardActions {
  load: (userId: string) => Promise<PersonProfile>;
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
    {shown && <PersonCard key={shown.userId} userId={shown.userId} name={shown.name} actions={actions} onClose={() => setShown(null)}
      onOpen={(userId, name) => setShown({ userId, name })} />}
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

export function PersonCard({ userId, name, actions, onClose, onOpen }: { userId: string; name: string; actions: PersonCardActions; onClose: () => void;
  /** Shows another person's card: someone in this one's organisation chart. */
  onOpen?: (userId: string, name: string) => void }) {
  const { t } = useTranslation();
  const presence = usePresence(userId);
  const alerting = useAvailabilityAlert(userId);
  const [person, setPerson] = useState<PersonProfile | null>(null);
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
        {(person?.jobTitle || person?.department) && <small>{[person.jobTitle, person.department].filter(Boolean).join(" · ")}</small>}
        {presence && <p>{t(`presence.${availabilityName(presence.availability)}`)}</p>}
      </div>
      <button type="button" className="bc-person-close" aria-label={t("person.close")} onClick={onClose} autoFocus>×</button>
    </header>
    {person?.timeZone && <LocalTime timeZone={person.timeZone} />}
    {presence?.outsideWorkHours && <p className="bc-person-time">{t("presence.outsideWorkHours")}</p>}
    {presence?.workLocation ? <p className="bc-person-place">{t(workLocationLabelKey(presence.workLocation))}</p> : null}
    {presence?.message && <p className="bc-person-note">{presence.message}</p>}
    {presence?.outOfOffice && <p className="bc-person-note">{t("presence.outOfOffice")}{presence.outOfOfficeMessage ? `: ${presence.outOfOfficeMessage}` : ""}</p>}
    {person?.email && <p className="bc-person-email"><a href={`mailto:${person.email}`}>{person.email}</a>
      <button type="button" aria-label={t("person.copyEmail")} onClick={() => void copy()}><CopyOutlined aria-hidden="true" /></button>
      {copied && <span role="status">{t("person.copied")}</span>}</p>}
    {person && (person.managers.length > 0 || person.directReports.length > 0) && <section className="bc-person-org" aria-label={t("person.orgChart")}>
      <h3>{t("person.orgChart")}</h3>
      {/* From the top of the chain down to this person, then the people who report to them. */}
      <ol>{[...person.managers].reverse().map((manager) => <li key={manager.userId}><OrgButton person={manager} onOpen={onOpen} /></li>)}
        <li aria-current="true"><strong>{person.displayName}</strong></li></ol>
      {person.directReports.length > 0 && <>
        <h4>{t("person.directReports", { count: String(person.directReports.length) })}</h4>
        <ul>{person.directReports.map((report) => <li key={report.userId}><OrgButton person={report} onOpen={onOpen} /></li>)}</ul>
      </>}
    </section>}
    <div className="bc-person-actions">
      <button type="button" onClick={() => { actions.chat(userId); onClose(); }}><MessageOutlined aria-hidden="true" /> {t("person.chat")}</button>
      <button type="button" onClick={() => { actions.call(userId, false); onClose(); }}><PhoneOutlined aria-hidden="true" /> {t("person.call")}</button>
      <button type="button" onClick={() => { actions.call(userId, true); onClose(); }}><VideoCameraOutlined aria-hidden="true" /> {t("person.videoCall")}</button>
    </div>
    {/* Told when they become available (T-360), kept on this device. */}
    <label className="bc-person-alert"><input type="checkbox" checked={alerting}
      onChange={(event) => setAvailabilityAlert({ userId, name: person?.displayName ?? name }, event.target.checked)} />{t("person.notifyAvailable")}</label>
  </div>;
}

function OrgButton({ person, onOpen }: { person: OrgPerson; onOpen?: (userId: string, name: string) => void }) {
  const label = <>{person.displayName}{person.jobTitle && <small> · {person.jobTitle}</small>}</>;
  return onOpen ? <button type="button" className="bc-person-org-link" onClick={() => onOpen(person.userId, person.displayName)}>{label}</button> : <span>{label}</span>;
}

/** Hours from my clock to theirs at `now`, e.g. 7 or -3.5 (T-480). */
export function hoursAhead(timeZone: string, now = new Date()): number {
  const wall = (zone?: string) => {
    const parts = new Intl.DateTimeFormat("en-US", { timeZone: zone, hourCycle: "h23", year: "numeric", month: "numeric", day: "numeric",
      hour: "numeric", minute: "numeric" }).formatToParts(now);
    const part = (type: string) => Number(parts.find((p) => p.type === type)?.value ?? 0);
    return Date.UTC(part("year"), part("month") - 1, part("day"), part("hour"), part("minute"));
  };
  return Math.round((wall(timeZone) - wall(undefined)) / 900_000) / 4;
}

/** Their local time on the card, and how far it is from mine (T-480); it keeps time while the card is open. */
function LocalTime({ timeZone }: { timeZone: string }) {
  const { t, i18n } = useTranslation();
  const [now, setNow] = useState(() => new Date());
  useEffect(() => {
    const timer = window.setInterval(() => setNow(new Date()), 30_000);
    return () => window.clearInterval(timer);
  }, []);
  let time: string;
  try {
    time = now.toLocaleTimeString(i18n?.language, { timeZone, hour: "numeric", minute: "2-digit" });
  } catch {
    return null; // a time zone this browser does not know
  }
  const ahead = hoursAhead(timeZone, now);
  const hours = String(Math.abs(ahead));
  return <p className="bc-person-time">
    {[t("person.localTime", { time }), ahead !== 0 ? t(ahead > 0 ? "person.hoursAhead" : "person.hoursBehind", { hours }) : null].filter(Boolean).join(" · ")}
  </p>;
}
