import { EditOutlined } from "@ant-design/icons";
import { useQuery } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import type { UserEvent } from "../../api/types";
import { onEvent } from "../../realtime/gateway";

/**
 * A chat's website tabs (T-043), after Chat / Files / Photos: each opens its page in a new browser tab, never framed (docs/00 D31).
 * Members who are not guests add, rename and remove them, when the website app is allowed to them.
 */
export function ChatWebsiteTabs({ conversationId, canChange }: { conversationId: string; canChange: boolean }) {
  const { t } = useTranslation();
  const tabs = useQuery({ queryKey: ["chats", conversationId, "tabs"], queryFn: () => api.chatTabs(conversationId) });
  const [adding, setAdding] = useState(false);
  const [renaming, setRenaming] = useState<{ id: string; name: string } | null>(null);
  const [name, setName] = useState("");
  const [url, setUrl] = useState("");
  const [error, setError] = useState<string | null>(null);
  // Someone else in the chat changed its tabs.
  const { refetch } = tabs;
  useEffect(() => onEvent((event: UserEvent) => {
    if (event.type === "chat.tabs.changed" && (event.payload as { conversationId?: string }).conversationId === conversationId) void refetch();
  }), [conversationId, refetch]);
  const run = (work: Promise<unknown>, done: () => void) => {
    setError(null);
    void work.then(async () => { done(); await tabs.refetch(); })
      .catch((failure: unknown) => setError(failure instanceof Error ? failure.message : t("people.failed")));
  };
  return <>
    {(tabs.data ?? []).map((site) => <span key={site.id} className="bc-channel-site">
      <a href={site.url} target="_blank" rel="noopener noreferrer">{site.name}</a>
      {canChange && <button type="button" className="bc-chat-action" aria-label={t("posts.renameTab", { name: site.name })}
        onClick={() => { setError(null); setAdding(false); setRenaming({ id: site.id, name: site.name }); }}><EditOutlined aria-hidden="true" /></button>}
      {canChange && <button type="button" className="bc-chat-action" aria-label={t("posts.removeTab", { name: site.name })}
        onClick={() => run(api.removeChatTab(conversationId, site.id), () => undefined)}>×</button>}
    </span>)}
    {canChange && <button type="button" className="bc-chat-action" aria-label={t("posts.addTab")} aria-expanded={adding}
      onClick={() => { setRenaming(null); setAdding((open) => !open); }}>+</button>}
    {renaming && <form className="bc-channel-addtab" aria-label={t("posts.renameTabTitle")} onSubmit={(event) => {
      event.preventDefault();
      run(api.renameChatTab(conversationId, renaming.id, renaming.name.trim()), () => setRenaming(null));
    }}>
      <input aria-label={t("posts.tabName")} value={renaming.name} maxLength={64} autoFocus onChange={(event) => setRenaming({ ...renaming, name: event.target.value })} />
      <button type="submit" className="bc-people-primary" disabled={!renaming.name.trim()}>{t("posts.saveTab")}</button>
      <button type="button" className="bc-chat-action" onClick={() => setRenaming(null)}>{t("posts.cancel")}</button>
    </form>}
    {adding && <form className="bc-channel-addtab" aria-label={t("posts.addTab")} onSubmit={(event) => {
      event.preventDefault();
      run(api.addChatTab(conversationId, name.trim(), url.trim()), () => { setAdding(false); setName(""); setUrl(""); });
    }}>
      <input aria-label={t("posts.tabName")} placeholder={t("posts.tabName")} value={name} maxLength={64} onChange={(event) => setName(event.target.value)} />
      <input aria-label={t("posts.tabUrl")} placeholder="https://" type="url" value={url} onChange={(event) => setUrl(event.target.value)} />
      <button type="submit" className="bc-people-primary" disabled={!name.trim() || !url.trim().startsWith("https://")}>{t("posts.saveTab")}</button>
    </form>}
    {error && <p className="bc-composer-error" role="alert">{error}</p>}
  </>;
}
