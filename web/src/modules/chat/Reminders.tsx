import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router-dom";
import { api } from "../../api/client";
import { ReminderStatus, type MessageReminder, type UserEvent } from "../../api/types";
import { onEvent } from "../../realtime/gateway";
import { REMINDERS_CHANGED_EVENT, RemindMe, useWhen } from "./RemindMe";

/** Message reminders (T-046): set from a message, listed in the chat list's Reminders view, private to the person. */
export const remindersKey = ["me", "reminders"] as const;

/** The person's reminders, kept fresh when one is set, changed or comes due on any device. */
export function useReminders(enabled = true) {
  const queryClient = useQueryClient();
  const query = useQuery({ queryKey: remindersKey, queryFn: api.reminders, enabled });
  useEffect(() => onEvent((event: UserEvent) => {
    if (event.type === "reminders.changed" || event.type === "reminder.due") void queryClient.invalidateQueries({ queryKey: remindersKey });
  }), [queryClient]);
  useEffect(() => {
    const refresh = () => void queryClient.invalidateQueries({ queryKey: remindersKey });
    window.addEventListener(REMINDERS_CHANGED_EVENT, refresh);
    return () => window.removeEventListener(REMINDERS_CHANGED_EVENT, refresh);
  }, [queryClient]);
  return query;
}

const GROUPS = [["due", ReminderStatus.Due], ["upcoming", ReminderStatus.Upcoming], ["completed", ReminderStatus.Completed]] as const;

/** Where a reminder's message opens: its channel post, or the chat at the message. */
export function reminderTarget(item: MessageReminder): string {
  return item.teamId && item.channelId
    ? `/teams?team=${item.teamId}&channel=${item.channelId}&post=${item.conversationId}`
    : `/chat?c=${item.conversationId}&s=${item.message.sequence}&m=${item.messageId}`;
}

/** The Reminders view: due, upcoming and completed, each opened, completed, moved or removed from here. */
export function RemindersPanel({ nameOf }: { nameOf?: (userId: string) => string }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const when = useWhen();
  const reminders = useReminders();
  const [editing, setEditing] = useState<string | null>(null);
  const refresh = () => queryClient.invalidateQueries({ queryKey: remindersKey });
  const list = reminders.data ?? [];

  if (reminders.isLoading) return <p className="bc-chat-status">{t("app.loading")}</p>;
  if (list.length === 0) return <p className="bc-chat-status">{t("reminders.empty")}</p>;
  return <div className="bc-chat-saved" aria-label={t("reminders.title")}>
    {GROUPS.map(([group, status]) => {
      const items = list.filter((item) => item.status === status);
      return items.length === 0 ? null : <div key={group} role="group" aria-label={t(`reminders.group.${group}`)}>
        <div className="bc-chat-section-label">{t(`reminders.group.${group}`)}</div>
        {items.map((item) => <div className="bc-chat-saved-item bc-reminder-item" key={item.id}>
          <button type="button" className="bc-chat-conversation" onClick={() => navigate(reminderTarget(item))}>
            <span className="bc-chat-conversation-copy">
              <strong>{status === ReminderStatus.Completed ? t("reminders.completedAt", { when: when(item.completedAt ?? item.dueAt) }) : when(item.dueAt)}</strong>
              <span>{nameOf ? `${nameOf(item.message.senderId)}: ` : ""}{item.message.bodyText}</span>
            </span>
          </button>
          <span className="bc-reminder-actions">
            <button type="button" className="bc-chat-action" onClick={() => void api.completeReminder(item.messageId, status !== ReminderStatus.Completed).then(refresh)}>
              {t(status === ReminderStatus.Completed ? "reminders.reopen" : "reminders.complete")}</button>
            {editing === item.id
              ? <RemindMe onSet={(at) => api.setReminder(item.messageId, at.toISOString())} editing startOpen onDone={() => setEditing(null)} />
              : <button type="button" className="bc-chat-action" onClick={() => setEditing(item.id)}>{t("reminders.edit")}</button>}
            <button type="button" className="bc-chat-action" onClick={() => void api.removeReminder(item.messageId).then(refresh)}>{t("reminders.remove")}</button>
          </span>
        </div>)}
      </div>;
    })}
  </div>;
}
