import { request } from "./client";

/** An incoming webhook (T-210); `url` only right after creating it. */
export interface IncomingWebhook {
  id: string; name: string; conversationId: string | null; teamId: string | null; channelId: string | null; enabled: boolean;
  createdAt: string; lastUsedAt: string | null; url?: string | null;
}

/** Where a webhook posts: one chat, or one channel. */
export type WebhookTarget = { conversationId: string } | { teamId: string; channelId: string };

export const webhooksApi = {
  mine: (target: WebhookTarget) => request<IncomingWebhook[]>("GET", `/api/v1/webhooks?${"conversationId" in target
    ? `conversationId=${target.conversationId}` : `channelId=${target.channelId}`}`),
  create: (name: string, target: WebhookTarget) => request<IncomingWebhook>("POST", "/api/v1/webhooks", { name, ...target }),
  setEnabled: (id: string, enabled: boolean) => request<IncomingWebhook>("PUT", `/api/v1/webhooks/${id}/enabled`, { enabled }),
  remove: (id: string) => request<boolean>("DELETE", `/api/v1/webhooks/${id}`),
};
