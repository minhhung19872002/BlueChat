import { EditOutlined } from "@ant-design/icons";
import { useQuery } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import { appsApi } from "../../api/apps";
import type { UserEvent } from "../../api/types";
import { onEvent } from "../../realtime/gateway";

/**
 * A chat's tabs after Chat / Files / Photos: websites (T-043), each opening its page in a new browser tab, never framed (docs/00 D31);
 * and tabs of the organisation's apps (T-086, D87), which open framed in the chat (`onOpen`). Members who are not guests add,
 * rename and remove them: website tabs when the website app is allowed to them, app tabs while the app is on.
 */
export function ChatWebsiteTabs({ conversationId, canChange, websiteAllowed = canChange, selected, onOpen }: {
  conversationId: string; canChange: boolean; websiteAllowed?: boolean;
  /** The open tab of the chat, `app:<tab id>` for an app's tab. */
  selected?: string;
  onOpen?: (tabId: string) => void;
}) {
  const { t } = useTranslation();
  const tabs = useQuery({ queryKey: ["chats", conversationId, "tabs"], queryFn: () => api.chatTabs(conversationId) });
  const apps = useQuery({ queryKey: ["apps", "available"], queryFn: appsApi.available, enabled: canChange && Boolean(onOpen) });
  const choices = onOpen ? apps.data ?? [] : [];
  const [adding, setAdding] = useState(false);
  const [renaming, setRenaming] = useState<{ id: string; name: string } | null>(null);
  const [name, setName] = useState("");
  const [url, setUrl] = useState("");
  // "" for a website, or the app's id.
  const [kind, setKind] = useState("");
  const appChosen = kind !== "" || !websiteAllowed;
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
    {(tabs.data ?? []).map((site) => site.app ? <span key={site.id} className="bc-channel-site">
      <button type="button" role="tab" id={`bc-tab-app:${site.id}`} aria-selected={selected === `app:${site.id}`} aria-controls={`bc-tabpanel-app:${site.id}`}
        tabIndex={selected === `app:${site.id}` ? 0 : -1} onClick={() => onOpen?.(site.id)}>{site.name}</button>
      {canChange && <button type="button" className="bc-chat-action" aria-label={t("posts.renameTab", { name: site.name })}
        onClick={() => { setError(null); setAdding(false); setRenaming({ id: site.id, name: site.name }); }}><EditOutlined aria-hidden="true" /></button>}
      {canChange && <button type="button" className="bc-chat-action" aria-label={t("posts.removeTab", { name: site.name })}
        onClick={() => run(api.removeChatTab(conversationId, site.id), () => undefined)}>×</button>}
    </span> : <span key={site.id} className="bc-channel-site">
      <a href={site.url} target="_blank" rel="noopener noreferrer">{site.name}</a>
      {canChange && websiteAllowed && <button type="button" className="bc-chat-action" aria-label={t("posts.renameTab", { name: site.name })}
        onClick={() => { setError(null); setAdding(false); setRenaming({ id: site.id, name: site.name }); }}><EditOutlined aria-hidden="true" /></button>}
      {canChange && websiteAllowed && <button type="button" className="bc-chat-action" aria-label={t("posts.removeTab", { name: site.name })}
        onClick={() => run(api.removeChatTab(conversationId, site.id), () => undefined)}>×</button>}
    </span>)}
    {canChange && (websiteAllowed || choices.length > 0) && <button type="button" className="bc-chat-action" aria-label={t("posts.addTab")} aria-expanded={adding}
      onClick={() => { setRenaming(null); setAdding((open) => !open); }}>+</button>}
    {renaming && <form className="bc-channel-addtab" aria-label={t("posts.renameTabTitle")} onSubmit={(event) => {
      event.preventDefault();
      run(api.renameChatTab(conversationId, renaming.id, renaming.name.trim()), () => setRenaming(null));
    }}>
      <input aria-label={t("posts.tabName")} value={renaming.name} maxLength={64} autoFocus onChange={(event) => setRenaming({ ...renaming, name: event.target.value })} />
      <button type="submit" className="bc-people-primary" disabled={!renaming.name.trim()}>{t("chat.save")}</button>
      <button type="button" className="bc-chat-action" onClick={() => setRenaming(null)}>{t("posts.cancel")}</button>
    </form>}
    {adding && <form className="bc-channel-addtab" aria-label={t("posts.addTab")} onSubmit={(event) => {
      event.preventDefault();
      const appId = appChosen ? kind || choices[0]?.id : undefined;
      run(api.addChatTab(conversationId, name.trim(), appId ? "" : url.trim(), appId), () => { setAdding(false); setName(""); setUrl(""); setKind(""); });
    }}>
      <input aria-label={t("posts.tabName")} placeholder={t("posts.tabName")} value={name} maxLength={64} onChange={(event) => setName(event.target.value)} />
      {choices.length > 0 && <select aria-label={t("posts.tabKind")} value={kind || (websiteAllowed ? "" : choices[0]!.id)} onChange={(event) => setKind(event.target.value)}>
        {websiteAllowed && <option value="">{t("posts.tabWebsite")}</option>}
        {choices.map((item) => <option key={item.id} value={item.id}>{item.name}</option>)}
      </select>}
      {!appChosen && <input aria-label={t("posts.tabUrl")} placeholder="https://" type="url" value={url} onChange={(event) => setUrl(event.target.value)} />}
      <button type="submit" className="bc-people-primary" disabled={!name.trim() || (!appChosen && !url.trim().startsWith("https://"))}>{t("posts.saveTab")}</button>
    </form>}
    {error && <p className="bc-composer-error" role="alert">{error}</p>}
  </>;
}
