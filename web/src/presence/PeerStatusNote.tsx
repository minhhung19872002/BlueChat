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
