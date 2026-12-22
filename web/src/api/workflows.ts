import { request } from "./client";
import type { WebhookTarget } from "./webhooks";

/** What the owner fills in: `weekdays` has bit 0 = Monday; `dayOfMonth` is used instead when set. */
export interface WorkflowDraft { name: string; text: string; weekdays: number; dayOfMonth: number | null; minuteOfDay: number; timeZone: string }

/** A message posted into a chat or channel on a schedule, as its owner (T-911). */
export interface Workflow extends WorkflowDraft {
  id: string; conversationId: string | null; teamId: string | null; channelId: string | null; enabled: boolean;
  nextRunAt: string | null; lastRunAt: string | null; lastRunFailed: boolean;
}

export const workflowsApi = {
  mine: (target: WebhookTarget) => request<Workflow[]>("GET", `/api/v1/workflows?${"conversationId" in target
    ? `conversationId=${target.conversationId}` : `channelId=${target.channelId}`}`),
  create: (target: WebhookTarget, draft: WorkflowDraft) => request<Workflow>("POST", "/api/v1/workflows", { ...target, draft }),
  update: (id: string, draft: WorkflowDraft) => request<Workflow>("PUT", `/api/v1/workflows/${id}`, draft),
  setEnabled: (id: string, enabled: boolean) => request<Workflow>("PUT", `/api/v1/workflows/${id}/enabled`, { enabled }),
  remove: (id: string) => request<boolean>("DELETE", `/api/v1/workflows/${id}`),
};
