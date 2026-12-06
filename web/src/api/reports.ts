import { request } from "./client";

export interface CallQualitySummary {
  totals: { calls: number; reports: number; poor: number; unclassified: number; poorShare: number };
  byConnection: { connection: string; reports: number; poor: number; poorShare: number }[];
  worstCalls: { callId: string; startedAt: string; people: number; reports: number; poor: number; rttMsMax: number | null; lossMax: number | null; jitterMsMax: number | null }[];
}
export interface CallQualityReport {
  userId: string; displayName: string; from: string; to: string; quality: number; audioPackets: number; rttMsAvg: number | null; rttMsMax: number | null;
  lossUpAvg: number | null; lossDownAvg: number | null; jitterMsAvg: number | null; connection: string | null;
}

export const reportsApi = {
  callQuality: (from: string, to: string) =>
    request<CallQualitySummary>("GET", `/api/v1/admin/reports/call-quality?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`),
  callQualityOfCall: (callId: string) => request<CallQualityReport[]>("GET", `/api/v1/admin/reports/call-quality/calls/${callId}`),
};
