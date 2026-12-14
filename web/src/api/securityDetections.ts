import { request } from "./client";

/** What a security detection caught (T-525); numbers as the server's enum. */
export const DETECTION_KINDS = ["blockedFile", "impersonation", "suspectedBot", "blockedBot"] as const;

export interface SecurityDetection {
  id: string; kind: number; at: string; userId: string | null; userName: string | null; subject: string; detail: string | null;
  conversationId: string | null; callId: string | null;
}

export interface SecurityDetections { counts: { kind: number; count: number }[]; items: SecurityDetection[]; truncated: boolean }

export const securityDetectionsApi = {
  list: (kind: number | null, from: string, to: string) => {
    const query = new URLSearchParams();
    if (kind !== null) query.set("kind", String(kind));
    if (from) query.set("from", from);
    if (to) query.set("to", to);
    const text = query.toString();
    return request<SecurityDetections>("GET", `/api/v1/admin/security-detections${text ? `?${text}` : ""}`);
  },
};

/** The list as CSV (RFC 4180), for "export detailed data for further investigation". */
export function detectionsCsv(items: SecurityDetection[], kindName: (kind: number) => string): string {
  const cell = (value: string | null) => {
    const text = value ?? "";
    // A leading =, +, - or @ would run as a formula in a spreadsheet.
    const safe = /^[=+\-@\t\r]/.test(text) ? `'${text}` : text;
    return /[",\r\n]/.test(safe) ? `"${safe.replace(/"/g, '""')}"` : safe;
  };
  const rows = [["time", "kind", "person", "subject", "detail", "chat", "call"],
    ...items.map((item) => [item.at, kindName(item.kind), item.userName ?? item.userId, item.subject, item.detail, item.conversationId, item.callId])];
  return rows.map((row) => row.map(cell).join(",")).join("\r\n") + "\r\n";
}
