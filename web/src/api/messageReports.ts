import { request } from "./client";

/** Why a message is reported (T-324); numbers as the server's enum. */
export const REPORT_REASONS = ["spam", "phishing", "harmful", "other"] as const;
export type ReportReason = (typeof REPORT_REASONS)[number];
export const REPORT_STATUSES = ["open", "dismissed", "actioned"] as const;

export interface MessageReport {
  id: string; conversationId: string; messageId: string | null;
  /** A reported call (T-328) instead of a message. */
  callId?: string | null; reporterId: string; reporterName: string | null; senderId: string | null;
  senderName: string | null; reason: number; note: string | null; text: string; status: number; createdAt: string;
  reviewedBy: string | null; reviewedAt: string | null; reviewNote: string | null;
  /** The participants a meeting's report names (T-820). */
  reported?: { userId: string; displayName: string | null }[] | null;
}

export const messageReportsApi = {
  report: (conversationId: string, messageId: string, reason: ReportReason, note: string) =>
    request<MessageReport>("POST", `/api/v1/chats/${conversationId}/messages/${messageId}/report`, { reason: REPORT_REASONS.indexOf(reason), note: note.trim() || null }),
  /** A meeting's report may name participants (T-820). */
  reportCall: (callId: string, reason: ReportReason, note: string, participantIds: string[] = []) =>
    request<MessageReport>("POST", `/api/v1/calls/${callId}/report`,
      { reason: REPORT_REASONS.indexOf(reason), note: note.trim() || null, participantIds: participantIds.length > 0 ? participantIds : null }),
  list: (status: number | null) => request<MessageReport[]>("GET", `/api/v1/admin/message-reports${status === null ? "" : `?status=${status}`}`),
  review: (id: string, status: 1 | 2, note: string) => request<MessageReport>("POST", `/api/v1/admin/message-reports/${id}/review`, { status, note: note.trim() || null }),
};
