import type { QueryClient } from "@tanstack/react-query";
import { api } from "../../api/client";
import { nextDraftRevision } from "../../api/draftRevision";
import { ConversationType, type Conversation, type Draft, type Person } from "../../api/types";
import type { CloudFile } from "./CloudFilePicker";
import { heldFiles, holdFiles } from "./heldFiles";

// Starting a chat in one step (T-993, docs/00 D153): what is written before the chat exists, and which chat the chosen people already have.

/** What the message box and the held files (heldFiles.ts) of a chat that does not exist yet are kept under. */
export const NEW_CHAT = "new-chat";

export interface Typed { html: string; text: string; importance: number }
interface Kept { people: Person[]; title: string; typed: Typed }
const NOTHING: Typed = { html: "", text: "", importance: 0 };
let kept: Kept = { people: [], title: "", typed: NOTHING };

/** What was left in "New chat": closing it by mistake loses nothing while something is written or attached. */
export function keptNewChat(): Kept {
  const files = heldFiles(NEW_CHAT);
  return kept.typed.text.trim() || files.files.length + files.cloud.length > 0 ? kept : { people: [], title: "", typed: NOTHING };
}
export function keepNewChat(change: Partial<Kept>): void { kept = { ...kept, ...change }; }
export function forgetNewChat(): void {
  kept = { people: [], title: "", typed: NOTHING };
  holdFiles(NEW_CHAT, [], []);
}

const OUTSIDE = "outside:";
/** Someone of another organisation, known only by the address typed in the To field. */
export const outsider = (address: string): Person => ({ userId: `${OUTSIDE}${address.toLowerCase()}`, displayName: address, email: address, isGuest: false });
export const isOutsider = (person: Person): boolean => person.userId.startsWith(OUTSIDE);
export const isAddress = (text: string): boolean => /^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(text) && text.length <= 320;

/** How many of the latest group chats are looked through for the same people: the server has no such question to ask, so each is read. */
export const GROUPS_SEARCHED = 30;

/**
 * The chat these people already have with me: the one-to-one chat, or the latest group chat of exactly them. Hidden ones count too.
 * A group with a name typed is a new one, and an outside address is only known to the server.
 */
export async function findExistingChat(queryClient: QueryClient, people: Person[], title: string, me: string | undefined): Promise<Conversation | null> {
  if (people.length === 0 || people.some(isOutsider)) return null;
  const all = await queryClient.fetchQuery({ queryKey: ["chats", "with-hidden"], queryFn: () => api.allConversations(), staleTime: 10_000 });
  if (people.length === 1) {
    const other = people[0]!.userId;
    return all.find((chat) => other === me ? chat.type === ConversationType.Self : chat.type === ConversationType.OneOnOne && !chat.hasLeft
      && (chat.directUserOneId === other || chat.directUserTwoId === other)) ?? null;
  }
  if (title.trim()) return null;
  const wanted = new Set(people.map((person) => person.userId));
  const time = (chat: Conversation) => Date.parse(chat.lastMessageAt ?? chat.createdAt ?? "") || 0;
  const groups = all.filter((chat) => chat.type === ConversationType.Group && !chat.hasLeft && !chat.external)
    .sort((a, b) => time(b) - time(a)).slice(0, GROUPS_SEARCHED);
  for (let at = 0; at < groups.length; at += 6) {
    const batch = groups.slice(at, at + 6);
    const members = await Promise.all(batch.map((chat) => queryClient.fetchQuery({ queryKey: ["chat", chat.id, "members"], queryFn: () => api.members(chat.id), staleTime: 30_000 })
      .catch(() => [])));
    const found = batch.find((_, index) => {
      const others = members[index]!.filter((member) => member.userId !== me);
      return others.length === wanted.size && others.every((member) => wanted.has(member.userId));
    });
    if (found) return found;
  }
  return null;
}

const escaped = (text: string) => {
  const element = document.createElement("p");
  element.textContent = text;
  return element.outerHTML;
};
/** Plain text as the editor writes it: a paragraph for each line. */
export const paragraphs = (text: string): string => text.split(/\r?\n/).map(escaped).join("");

/** Puts text and files after what is already waiting in a chat's message box. Nothing is sent. */
export async function putInDraft(queryClient: QueryClient, chatId: string, typed: Typed, files: File[] = [], cloud: CloudFile[] = []): Promise<void> {
  if (typed.text.trim()) {
    const draft = (await api.drafts()).find((item) => item.conversationId === chatId);
    const next: Draft = {
      conversationId: chatId,
      text: draft?.text.trim() ? `${draft.text}\n${typed.text}` : typed.text,
      html: `${draft?.html ?? (draft?.text ? paragraphs(draft.text) : "")}${typed.html || paragraphs(typed.text)}`,
      importance: typed.importance || (draft?.importance ?? 0),
      replyToMessageId: draft?.replyToMessageId ?? null,
      updatedAt: new Date().toISOString(),
    };
    // Saved first: a list of drafts read meanwhile must not say it is gone.
    await api.saveDraft(chatId, next.text, next.replyToMessageId, next.importance, next.html ?? "", nextDraftRevision());
    await queryClient.cancelQueries({ queryKey: ["chat", "drafts"] });
    queryClient.setQueryData<Draft[]>(["chat", "drafts"], (current) => [...(current ?? []).filter((item) => item.conversationId !== chatId), next]);
  }
  if (files.length + cloud.length > 0) {
    const waiting = heldFiles(chatId);
    holdFiles(chatId, [...waiting.files, ...files], [...waiting.cloud, ...cloud]);
  }
}
