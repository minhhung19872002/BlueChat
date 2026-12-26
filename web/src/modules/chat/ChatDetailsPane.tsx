import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { dateFormat } from "../../format";
import { api } from "../../api/client";
import { fileObjectUrl } from "../../api/tus";
import type { ConversationMember } from "../../api/types";
import { PresenceDot } from "../../presence/PresenceDot";
import { PersonName } from "../../presence/PersonCard";
import "./ChatDetailsPane.css";

/** "The People section shows up to seven members of the chat"; shared items shown before "See all". */
const PEOPLE = 7;
const SHARED = 8;

/**
 * Chat details (T-749; Microsoft Support "Show chat info in Microsoft Teams", read 2026-12-20): "A pane showing a member list, pinned posts,
 * and shared links and files will open to the right of the chat", for "one-on-one, group and meeting chats". Up to seven people with their
 * status and "See all"; the pinned message; files and links shared in the chat, newest first, with "See all" opening their tab.
 */
export function ChatDetailsPane({ conversationId, members, onClose, onSeeAllPeople, onSeeShared, onJump }: {
  conversationId: string; members: ConversationMember[]; onClose: () => void;
  onSeeAllPeople?: () => void; onSeeShared: (tab: "files" | "links") => void; onJump: (sequence: number, messageId: string) => void;
}) {
  const { t, i18n } = useTranslation();
  const pinned = useQuery({ queryKey: ["chat", conversationId, "pinned"], queryFn: () => api.pinnedMessage(conversationId) });
  const files = useQuery({ queryKey: ["chat", conversationId, "details-files"], queryFn: () => api.chatFiles(conversationId, false) });
  const links = useQuery({ queryKey: ["chat", conversationId, "details-links"], queryFn: () => api.chatLinks(conversationId) });
  const shared = [
    ...(files.data ?? []).map((file) => ({ key: `f:${file.fileId}`, kind: "files" as const, label: file.name, fileId: file.fileId, sentAt: file.sentAt, sequence: file.sequence, messageId: file.messageId })),
    ...(links.data ?? []).map((link) => ({ key: `l:${link.messageId}:${link.url}`, kind: "links" as const, label: link.url, fileId: null, sentAt: link.sentAt, sequence: link.sequence, messageId: link.messageId })),
  ].sort((a, b) => b.sentAt.localeCompare(a.sentAt));
  // "Select More options on the right to copy, download or view files and links in the chat."
  const [menu, setMenu] = useState<string | null>(null);
  const openFile = async (fileId: string, name: string, download: boolean) => {
    const url = await fileObjectUrl(fileId);
    if (!download) { window.open(url, "_blank", "noopener"); return; }
    const anchor = document.createElement("a");
    anchor.href = url; anchor.download = name; anchor.click();
  };
  return <aside className="bc-chat-details" aria-label={t("chat.details.title")}
    onKeyDown={(event) => { if (event.key === "Escape") { event.stopPropagation(); onClose(); } }}>
    <header><h2>{t("chat.details.title")}</h2>
      <button type="button" className="bc-chat-more" aria-label={t("chat.details.close")} onClick={onClose}>×</button></header>
    <section aria-label={t("chat.details.people")}>
      <h3>{t("chat.details.people")} <small>{members.length}</small></h3>
      <ul>{members.slice(0, PEOPLE).map((member) => <li key={member.userId}>
        <span className="bc-presence-anchor"><PresenceDot userId={member.userId} /></span> <PersonName userId={member.userId} name={member.displayName} />
      </li>)}</ul>
      {members.length > PEOPLE && onSeeAllPeople && <button type="button" className="bc-link" onClick={onSeeAllPeople}>{t("chat.details.seeAll")}</button>}
    </section>
    <section aria-label={t("chat.details.pinned")}>
      <h3>{t("chat.details.pinned")}</h3>
      {pinned.data ? <button type="button" className="bc-chat-details-item" onClick={() => onJump(pinned.data!.message.sequence, pinned.data!.message.id)}>
        <strong>{members.find((member) => member.userId === pinned.data!.message.senderId)?.displayName ?? ""}</strong> {pinned.data.message.bodyText}</button>
        : pinned.isSuccess && <p>{t("chat.details.noPinned")}</p>}
    </section>
    <section aria-label={t("chat.details.shared")}>
      <h3>{t("chat.details.shared")}</h3>
      {shared.length === 0 && files.isSuccess && links.isSuccess && <p>{t("chat.details.noShared")}</p>}
      <ul>{shared.slice(0, SHARED).map((item) => <li key={item.key}>
        <button type="button" className="bc-chat-details-item" disabled={item.sequence === null || item.messageId === null}
          onClick={() => { if (item.sequence !== null && item.messageId) onJump(item.sequence, item.messageId); }}>
          <span>{item.label}</span> <small>{dateFormat(i18n?.language, { dateStyle: "short" }).format(new Date(item.sentAt))}</small></button>
        <span className="bc-chat-details-more">
          <button type="button" className="bc-chat-more" aria-haspopup="menu" aria-expanded={menu === item.key}
            aria-label={t("chat.details.moreOptions", { name: item.label })} onClick={() => setMenu(menu === item.key ? null : item.key)}>⋯</button>
          {menu === item.key && <span role="menu" onClick={() => setMenu(null)}>
            {item.fileId ? <>
              <button type="button" role="menuitem" onClick={() => void openFile(item.fileId!, item.label, false)}>{t("chat.details.view")}</button>
              <button type="button" role="menuitem" onClick={() => void openFile(item.fileId!, item.label, true)}>{t("chat.details.download")}</button>
            </> : <>
              <button type="button" role="menuitem" onClick={() => window.open(item.label, "_blank", "noopener,noreferrer")}>{t("chat.details.view")}</button>
              <button type="button" role="menuitem" onClick={() => void navigator.clipboard?.writeText(item.label)}>{t("chat.details.copyLink")}</button>
            </>}
          </span>}
        </span>
      </li>)}</ul>
      {shared.length > 0 && <span className="bc-chat-details-all">
        <button type="button" className="bc-link" onClick={() => onSeeShared("files")}>{t("chat.details.allFiles")}</button>
        <button type="button" className="bc-link" onClick={() => onSeeShared("links")}>{t("chat.details.allLinks")}</button></span>}
    </section>
  </aside>;
}
