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

/** A team's outgoing webhook (T-211); `key` (Base64, for checking the HMAC) only right after creating it. */
export interface OutgoingWebhook { id: string; teamId: string; name: string; description: string | null; callbackUrl: string; createdAt: string; key?: string | null }

export const outgoingWebhooksApi = {
  list: (teamId: string) => request<OutgoingWebhook[]>("GET", `/api/v1/teams/${teamId}/outgoing-webhooks`),
  create: (teamId: string, name: string, description: string | null, callbackUrl: string) =>
    request<OutgoingWebhook>("POST", `/api/v1/teams/${teamId}/outgoing-webhooks`, { name, description, callbackUrl }),
  remove: (teamId: string, id: string) => request<boolean>("DELETE", `/api/v1/teams/${teamId}/outgoing-webhooks/${id}`),
};
