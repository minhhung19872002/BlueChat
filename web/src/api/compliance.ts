import { sessionHeaders } from "../auth/auth";
import { config } from "../config";
import { request } from "./client";

/** Locations as server flags: 1 chats, 2 channel messages, 4 files shared in chats, 8 files shared in channels. Actions as
 * numbered: 0 retain, 1 delete, 2 retain then delete. */
export const RetentionLocation = { Chats: 1, ChannelMessages: 2, ChatFiles: 4, ChannelFiles: 8 } as const;
export const RetentionAction = { Retain: 0, Delete: 1, RetainThenDelete: 2 } as const;

export interface RetentionPolicy { id: string; name: string; locations: number; action: number; days: number; enabled: boolean;
  /** Scope (T-250): the people whose chats, the teams whose channels it covers; none of either covers everyone. */
  userIds?: string[]; teamIds?: string[];
  /** The same people and teams by name (T-965). */
  people?: { id: string; name: string }[] | null; teams?: { id: string; name: string }[] | null }
export interface RetentionPreview { chatsAfterDays: number | null; chatMessages: number; channelsAfterDays: number | null; channelMessages: number;
  chatFilesAfterDays?: number | null; chatFiles?: number; channelFilesAfterDays?: number | null; channelFiles?: number }
export interface LegalHold { id: string; name: string; userIds: string[]; teamIds: string[]; createdAt: string; releasedAt: string | null;
  /** What a released hold covered stays kept until then (T-964). */
  keptUntil?: string | null;
  /** Who and what is held, by name (T-963). */
  people?: { id: string; name: string }[] | null; teams?: { id: string; name: string }[] | null }

export const complianceApi = {
  policies: () => request<RetentionPolicy[]>("GET", "/api/v1/admin/compliance/retention"),
  preview: () => request<RetentionPreview>("GET", "/api/v1/admin/compliance/retention/preview"),
  createPolicy: (p: Omit<RetentionPolicy, "id">) => request<RetentionPolicy>("POST", "/api/v1/admin/compliance/retention", p),
  updatePolicy: (p: Omit<RetentionPolicy, "people" | "teams">) => request<RetentionPolicy>("PUT", `/api/v1/admin/compliance/retention/${p.id}`, p),
  deletePolicy: (id: string) => request<boolean>("DELETE", `/api/v1/admin/compliance/retention/${id}`),
  holds: () => request<LegalHold[]>("GET", "/api/v1/admin/compliance/holds"),
  /** Teams by name (private ones too), to place on hold (T-251). */
  teams: (q: string) => request<{ id: string; name: string; archived: boolean }[]>("GET", `/api/v1/admin/compliance/teams?q=${encodeURIComponent(q)}`),
  createHold: (name: string, userIds: string[], teamIds: string[]) => request<LegalHold>("POST", "/api/v1/admin/compliance/holds", { name, userIds, teamIds }),
  updateHold: (id: string, name: string, userIds: string[], teamIds: string[]) => request<LegalHold>("PUT", `/api/v1/admin/compliance/holds/${id}`, { name, userIds, teamIds }),
  releaseHold: (id: string) => request<LegalHold>("POST", `/api/v1/admin/compliance/holds/${id}/release`),
};

export interface EDiscoveryQuery { text?: string; senderIds?: string[]; from?: string; to?: string; locations: number }
/** A file put straight into a channel's Files tab, without a post (BUG-356). */
export interface EDiscoveryFile { fileId: string; teamId: string; teamName: string; channelId: string; channelName: string; authorId: string; authorName: string;
  savedAt: string; name: string; size: number; deleted: boolean; versions: number }
export interface EDiscoveryHit { messageId: string; conversationId: string; where: string; senderId: string; senderName: string; sentAt: string; text: string;
  deleted: boolean; versions: number;
  /** What the message carries beside its own text (BUG-301): a post's subject, forwarded copies, poll answers, card words, file names. */
  parts?: EDiscoveryPart[] }
export interface EDiscoveryPart { kind: "subject" | "forwarded" | "poll" | "card" | "file"; text: string; subject?: string | null; writerName?: string | null; sentAt?: string | null }

export const ediscoveryApi = {
  search: (q: EDiscoveryQuery) => request<{ total: number; first: EDiscoveryHit[]; filesTotal?: number; files?: EDiscoveryFile[] }>("POST", "/api/v1/admin/compliance/ediscovery/search", q),
  /** The export is a ZIP: fetched as bytes (a POST carries the query and the session's CSRF header). */
  export: async (q: EDiscoveryQuery): Promise<Blob> => {
    const res = await fetch(`${config().apiUrl}/api/v1/admin/compliance/ediscovery/export`, {
      method: "POST", headers: { "Content-Type": "application/json", ...sessionHeaders() }, body: JSON.stringify(q),
    });
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    return res.blob();
  },
};

export const SensitiveInfo = { CreditCard: 1, VnCitizenId: 2, Iban: 4 } as const;
export interface Segment { id: string; name: string; userIds: string[] }
export interface Barrier { id: string; segmentA: string; segmentB: string }
export interface DlpPolicy { id: string; name: string; types: number; keywords: string[]; locations: number; enabled: boolean;
  /** People may send anyway after giving a reason, which is audited (T-254). */
  allowOverride?: boolean }

export const barriersApi = {
  list: () => request<{ segments: Segment[]; barriers: Barrier[] }>("GET", "/api/v1/admin/compliance/barriers"),
  createSegment: (name: string, userIds: string[]) => request<Segment>("POST", "/api/v1/admin/compliance/segments", { name, userIds }),
  deleteSegment: (id: string) => request<boolean>("DELETE", `/api/v1/admin/compliance/segments/${id}`),
  createBarrier: (segmentA: string, segmentB: string) => request<Barrier>("POST", "/api/v1/admin/compliance/barriers", { segmentA, segmentB }),
  deleteBarrier: (id: string) => request<boolean>("DELETE", `/api/v1/admin/compliance/barriers/${id}`),
  dlp: () => request<DlpPolicy[]>("GET", "/api/v1/admin/compliance/dlp"),
  createDlp: (p: Omit<DlpPolicy, "id">) => request<DlpPolicy>("POST", "/api/v1/admin/compliance/dlp", p),
  deleteDlp: (id: string) => request<boolean>("DELETE", `/api/v1/admin/compliance/dlp/${id}`),
};
