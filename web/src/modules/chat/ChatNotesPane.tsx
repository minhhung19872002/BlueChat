import { useMemo } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import "../teams/ChannelPosts.css";
import "./ChatDetailsPane.css";
import { SharedNotesEditor, type NotesSource } from "./SharedNotesEditor";

/**
 * A group chat's notes beside it (T-1023; Microsoft Support "Use collaborative notes in Microsoft Teams chats", read 2026-12-28: "At the top
 * right of the chat window, select the Open notes icon."; "To close … select the same icon (Close notes). Your notes will remain there until
 * you edit or delete them."; "External guests can't edit notes."). Text being written is saved when the pane closes or another chat opens.
 */
export function ChatNotesPane({ conversationId, canEdit, external = false, nameOf, onClose }: {
  conversationId: string; canEdit: boolean;
  /** People of another organisation are in the chat: they have no part in these notes. */
  external?: boolean;
  nameOf: (userId: string) => string; onClose: () => void;
}) {
  const { t } = useTranslation();
  const source = useMemo<NotesSource>(() => ({
    load: () => api.chatNotes(conversationId), people: () => api.chatNotePeople(conversationId),
    save: (html, baseVersion) => api.saveChatNotes(conversationId, html, baseVersion),
    tick: (itemId, checked) => api.checkChatNoteItem(conversationId, itemId, checked),
    changed: (event) => event.type === "chat.notes" && (event.payload as { conversationId?: unknown } | null)?.conversationId === conversationId,
  }), [conversationId]);
  return <aside className="bc-chat-details bc-chat-notes" aria-label={t("chatNotes.title")}>
    <header><h2>{t("chatNotes.title")}</h2>
      <button type="button" className="bc-chat-more" aria-label={t("chatNotes.close")} onClick={onClose}>×</button></header>
    {external && <p className="bc-chat-status">{t("chatNotes.ownOrganisation")}</p>}
    <SharedNotesEditor source={source} label={t("chatNotes.title")} canEdit={canEdit} nameOf={nameOf} saveOnLeave />
  </aside>;
}
