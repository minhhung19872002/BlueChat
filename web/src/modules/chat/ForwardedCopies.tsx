import { useTranslation } from "react-i18next";
import type { ForwardedMessage } from "../../api/types";
import { SourceTime, type MessageSource } from "./SourceTime";

export interface ForwardedView { author: string; text: string; /** The headline of a channel post (T-980). */ subject?: string; /** Where it was sent, when the reader could be let in there. */ source?: MessageSource }

/** Who wrote each copy and when, as this reader names them: an app's message is the app's, and a writer the reader may not know comes with a name (BUG-102). */
export function forwardedViews(copies: ForwardedMessage[], currentUserId: string | null | undefined, you: string, nameOf: (userId: string) => string, withSource = true): ForwardedView[] {
  return copies.map((copy) => ({
    author: !copy.byApp && copy.senderId === currentUserId ? you : copy.senderName ?? nameOf(copy.senderId),
    text: copy.bodyText, ...(copy.subject ? { subject: copy.subject } : {}),
    ...(withSource ? { source: { conversationId: copy.conversationId, messageId: copy.messageId, sentAt: copy.sentAt } } : {}),
  }));
}

/** Messages forwarded with a chat message or a post. They say who wrote them and when, never where: the reader may not know that place. */
export function ForwardedCopies({ copies }: { copies: ForwardedView[] }) {
  const { t } = useTranslation();
  return <>{copies.map((copy, index) => <figure className="bc-chat-forwarded" key={index}>
    <figcaption><span>{t("chat.forwardedFrom", { author: copy.author })}</span>{copy.source && <> <SourceTime source={copy.source} /></>}</figcaption>
    {copy.subject && <strong>{copy.subject}</strong>}{copy.text && <p>{copy.text}</p>}</figure>)}</>;
}
