import { request } from "./client";

/** Locations as server flags: 1 chats, 2 channel messages. Actions as numbered: 0 retain, 1 delete, 2 retain then delete. */
export const RetentionLocation = { Chats: 1, ChannelMessages: 2 } as const;
export const RetentionAction = { Retain: 0, Delete: 1, RetainThenDelete: 2 } as const;

export interface RetentionPolicy { id: string; name: string; locations: number; action: number; days: number; enabled: boolean }
export interface RetentionPreview { chatsAfterDays: number | null; chatMessages: number; channelsAfterDays: number | null; channelMessages: number }
export interface LegalHold { id: string; name: string; userIds: string[]; teamIds: string[]; createdAt: string; releasedAt: string | null }

export const complianceApi = {
  policies: () => request<RetentionPolicy[]>("GET", "/api/v1/admin/compliance/retention"),
  preview: () => request<RetentionPreview>("GET", "/api/v1/admin/compliance/retention/preview"),
  createPolicy: (p: Omit<RetentionPolicy, "id">) => request<RetentionPolicy>("POST", "/api/v1/admin/compliance/retention", p),
  updatePolicy: (p: RetentionPolicy) => request<RetentionPolicy>("PUT", `/api/v1/admin/compliance/retention/${p.id}`, p),
  deletePolicy: (id: string) => request<boolean>("DELETE", `/api/v1/admin/compliance/retention/${id}`),
  holds: () => request<LegalHold[]>("GET", "/api/v1/admin/compliance/holds"),
  createHold: (name: string, userIds: string[], teamIds: string[]) => request<LegalHold>("POST", "/api/v1/admin/compliance/holds", { name, userIds, teamIds }),
  releaseHold: (id: string) => request<LegalHold>("POST", `/api/v1/admin/compliance/holds/${id}/release`),
};
