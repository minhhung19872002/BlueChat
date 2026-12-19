import "./BlockedContacts.css";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Button, Form } from "antd";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";

/**
 * "Settings > Privacy > Edit blocked contacts" (T-742; Microsoft Support "Block or unblock people outside your org in Microsoft Teams",
 * read 2026-12-20): the people of other organisations I blocked; "Find the person you'd like to unblock, and then select Unblock".
 */
export function BlockedContacts() {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [open, setOpen] = useState(false);
  const [busy, setBusy] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);
  const list = useQuery({ queryKey: ["me", "blocked-contacts"], queryFn: api.blockedContacts, enabled: open });
  const unblock = async (conversationId: string) => {
    setBusy(conversationId);
    setFailed(false);
    try {
      await api.answerExternal(conversationId, false);
      await list.refetch();
      void queryClient.invalidateQueries({ queryKey: ["chats"] });
    } catch {
      setFailed(true);
    } finally {
      setBusy(null);
    }
  };
  return <Form.Item label={t("settings.blockedContacts")} extra={t("settings.blockedContactsHelp")}>
    {!open ? <Button onClick={() => setOpen(true)}>{t("settings.editBlockedContacts")}</Button>
      : <div role="region" aria-label={t("settings.blockedContacts")}>
        {list.isError && <p role="alert">{t("settings.blockedContactsFailed")}</p>}
        {list.data && (list.data.length === 0 ? <p>{t("settings.noBlockedContacts")}</p>
          : <ul className="bc-blocked-contacts">{list.data.map((contact) => <li key={contact.conversationId}>
            <span><strong>{contact.displayName}</strong>{contact.email && <small> {contact.email}</small>}</span>{" "}
            <Button size="small" loading={busy === contact.conversationId} aria-label={t("settings.unblockNamed", { name: contact.displayName })}
              onClick={() => void unblock(contact.conversationId)}>{t("settings.unblock")}</Button>
          </li>)}</ul>)}
        {failed && <p role="alert">{t("settings.unblockFailed")}</p>}
      </div>}
  </Form.Item>;
}
