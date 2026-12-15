import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../api/client";
import { AppTabFrame } from "../modules/apps/AppTabFrame";
import { useSession } from "../store/session";

/**
 * The meeting's apps beside the call (T-684; Microsoft Support "Use meeting controls in Microsoft Teams", read 2026-12-15: "Apps" in the
 * meeting controls): the tabs of the meeting's chat (T-043, T-086). An app's tab opens framed here, a website in a new browser tab
 * (never framed, docs/00 D31). Tabs are added in the meeting's chat, where its members manage them.
 */
export function MeetingAppsPanel({ conversationId, onClose }: { conversationId: string; onClose: () => void }) {
  const { t } = useTranslation();
  const me = useSession((s) => s.me);
  const tabs = useQuery({ queryKey: ["chats", conversationId, "tabs"], queryFn: () => api.chatTabs(conversationId) });
  const [openId, setOpenId] = useState<string | null>(null);
  const shown = (tabs.data ?? []).find((tab) => tab.id === openId && tab.app);
  return (
    <aside className="bc-call-chat bc-call-apps" aria-label={t("call.apps")}>
      <header>
        <h2>{shown ? shown.name : t("call.apps")}</h2>
        {shown && <button type="button" onClick={() => setOpenId(null)}>{t("call.appsBack")}</button>}
        <button type="button" onClick={onClose}>{t("call.dismiss")}</button>
      </header>
      {shown?.app ? <div className="bc-call-apps-frame"><AppTabFrame key={shown.id} name={shown.name} app={shown.app}
        context={{ user: { displayName: me?.displayName ?? "", loginHint: me?.email ?? null }, tenant: { name: me?.tenantName ?? "" },
          chat: { id: conversationId, name: "" } }} /></div>
        : <div className="bc-call-apps-list">
          {tabs.isLoading && <p>{t("app.loading")}</p>}
          {tabs.isSuccess && tabs.data.length === 0 && <p>{t("call.appsNone")}</p>}
          <ul>
            {(tabs.data ?? []).map((tab) => <li key={tab.id}>
              {tab.app ? <button type="button" onClick={() => setOpenId(tab.id)}>{tab.name}</button>
                : <a href={tab.url} target="_blank" rel="noopener noreferrer">{tab.name}</a>}
            </li>)}
          </ul>
        </div>}
    </aside>
  );
}
