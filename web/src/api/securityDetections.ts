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

/** The list as CSV, for "export detailed data for further investigation". */
export function detectionsCsv(items: SecurityDetection[], kindName: (kind: number) => string): string {
  return csv([["time", "kind", "person", "subject", "detail", "chat", "call"],
    ...items.map((item) => [item.at, kindName(item.kind), item.userName ?? item.userId, item.subject, item.detail, item.conversationId, item.callId])]);
}

/** Rows as CSV (RFC 4180); a cell starting with =, +, - or @ is prefixed with ' so a spreadsheet does not run it as a formula. */
export function csv(rows: (string | null | undefined)[][]): string {
  const cell = (value: string | null | undefined) => {
    const text = value ?? "";
    const safe = /^[=+\-@\t\r]/.test(text) ? `'${text}` : text;
    return /[",\r\n]/.test(safe) ? `"${safe.replace(/"/g, '""')}"` : safe;
  };
  return rows.map((row) => row.map(cell).join(",")).join("\r\n") + "\r\n";
}

/** Has the browser save text as a CSV file. */
export function saveCsv(text: string, name: string) {
  const url = URL.createObjectURL(new Blob([text], { type: "text/csv;charset=utf-8" }));
  const a = document.createElement("a");
  a.href = url;
  a.download = name;
  a.click();
  URL.revokeObjectURL(url);
}
