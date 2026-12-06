import { useTranslation } from "react-i18next";
import { usePresence } from "./presenceStore";

/**
 * Above the box of a one-on-one chat (T-103): the other person's status message when they chose "Show when people message me",
 * and their out-of-office message while they are away.
 */
export function PeerStatusNote({ userId, name }: { userId: string; name: string }) {
  const { t } = useTranslation();
  const presence = usePresence(userId);
  if (!presence) return null;
  const notes = [
    presence.outOfOffice ? t("presence.peerOutOfOffice", { name, message: presence.outOfOfficeMessage ?? "" }) : null,
    presence.message && presence.showMessageWhenMessaging ? t("presence.peerMessage", { name, message: presence.message }) : null,
  ].filter((note): note is string => !!note);
  return notes.length ? <div className="bc-chat-peer-note" role="note">{notes.map((note) => <p key={note}>{note}</p>)}</div> : null;
}

const PERSON_ID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** The people a message being written mentions with @ (not @everyone, teams, channels or tags), at most three. */
export function mentionedPeople(html: string): string[] {
  if (!html.includes("mention")) return [];
  const ids = Array.from(new DOMParser().parseFromString(html, "text/html").querySelectorAll('[data-type="mention"][data-id]'))
    .map((element) => element.getAttribute("data-id") ?? "").filter((id) => PERSON_ID.test(id));
  return [...new Set(ids)].slice(0, 3);
}

/**
 * While writing (T-103): the status message of each person mentioned with @ who chose "Show when people message me", and their
 * out-of-office message. Microsoft: "If you want people to see your status when they message or @mention you, select Show when
 * people message me" (support.microsoft.com/en-us/teams/notifications-settings/set-your-status-message-in-microsoft-teams, read 2026-12-06).
 */
export function MentionedStatusNotes({ html, nameOf }: { html: string; nameOf: (userId: string) => string }) {
  return <>{mentionedPeople(html).map((userId) => <PeerStatusNote key={userId} userId={userId} name={nameOf(userId)} />)}</>;
}
