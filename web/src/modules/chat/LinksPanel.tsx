import { LinkOutlined } from "@ant-design/icons";
import { useTranslation } from "react-i18next";

export interface SharedLinkView { url: string; messageId: string; author: string; when: string }

/** The links shared in a chat or channel (T-345), newest first: open one, or go to the message it came from. */
export function LinksPanel({ links, loading, onShowMessage }: { links: SharedLinkView[]; loading: boolean; onShowMessage?: (link: SharedLinkView) => void }) {
  const { t } = useTranslation();
  if (loading) return <p className="bc-chat-status">{t("app.loading")}</p>;
  if (links.length === 0) return <p className="bc-chat-status">{t("links.none")}</p>;
  return <ul className="bc-files-list bc-links-list" aria-label={t("chat.tab.links")}>{links.map((link) => {
    let host = link.url;
    try { host = new URL(link.url).host; } catch { /* the server only lists absolute addresses */ }
    return <li key={`${link.messageId}:${link.url}`}>
      <LinkOutlined aria-hidden="true" />
      <span className="bc-link-main"><a href={link.url} target="_blank" rel="noopener noreferrer">{host}</a><small>{link.url}</small></span>
      <span className="bc-attachment-size">{link.author} · {link.when}</span>
      {onShowMessage && <button type="button" className="bc-chat-action" onClick={() => onShowMessage(link)}>{t("links.showMessage")}</button>}
    </li>;
  })}</ul>;
}
