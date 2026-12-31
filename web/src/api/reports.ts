import { config } from "../config";
import { request } from "./client";

export interface CallQualitySummary {
  totals: { calls: number; reports: number; poor: number; unclassified: number; poorShare: number;
    /** Video minutes judged, poor, and their share (docs/00 D53). */
    videoClassified?: number; videoPoor?: number; videoPoorShare?: number };
  byConnection: { connection: string; reports: number; poor: number; poorShare: number }[];
  worstCalls: { callId: string; startedAt: string; people: number; reports: number; poor: number; rttMsMax: number | null; lossMax: number | null; jitterMsMax: number | null;
    videoPoor?: number; videoFreezes?: number; videoFreezeMs?: number }[];
  /** Each week (from Monday 00:00 UTC) of the period (spec 10.2). */
  /** Judged audio minutes by kind of network: wired, wifi, mobile, vpn, unknown. */
  byNetwork?: { network: string; reports: number; poor: number; poorShare: number }[];
  /** "Rate My Call" (T-803): answers of the period, poor ones (1-2), the latest feedback. */
  ratings?: { rated: number; poor: number; poorShare: number; comments: { callId: string; userId: string; displayName: string; rating: number; comment: string; at: string }[] };
  /** Judged audio minutes by building of the tenant's building data; building null: from no known network. */
  byBuilding?: { building: string | null; reports: number; poor: number; poorShare: number }[];
  byWeek?: { weekStart: string; calls: number; reports: number; poor: number; poorShare: number; videoClassified: number; videoPoor: number }[];
}
export interface CallQualityReport {
  userId: string; displayName: string; from: string; to: string; quality: number; audioPackets: number; rttMsAvg: number | null; rttMsMax: number | null;
  lossUpAvg: number | null; lossDownAvg: number | null; jitterMsAvg: number | null; connection: string | null;
  videoQuality?: number; videoPackets?: number; videoFrameLossAvg?: number | null; videoLossAvg?: number | null;
  network?: string | null; building?: string | null; videoFreezes?: number | null; videoFreezeMs?: number | null;
  /** The person's audio as the media node received it over the minute (T-242): loss fraction and jitter (ms). */
  nodeLossUpAvg?: number | null; nodeJitterUpMsAvg?: number | null;
}

export interface UsageRow {
  userId: string; displayName: string; email: string | null; lastActivity: string | null; chatMessages: number; channelMessages: number;
  callsJoined: number; meetingsOrganized: number; meetingsAttended: number; callMinutes: number;
  /** Kinds of client used in the period (device usage): "windows", "web", "android", "ios". */
  platforms?: string[];
}
export interface UsageReport { from: string; to: string; activeUsers: number; chatMessages: number; channelMessages: number; callsJoined: number; callMinutes: number; people: UsageRow[];
  /** People active in each kind of client. */
  platformUsers?: Record<string, number> }

/** One team's use over the period (T-905); visibility: 0 public, 1 private, 2 org-wide. */
export interface TeamUsageRow {
  teamId: string; name: string; visibility: number; activeUsers: number; activeGuests: number; activeExternal: number; activeChannels: number;
  activeSharedChannels: number; meetings: number; posts: number; replies: number; mentions: number; reactions: number; urgentMessages: number; lastActivity: string | null;
}
/** One UTC day over all teams (T-929), or of one team (T-933). */
export interface TeamUsageDay { day: string; activeTeams: number; activePeople: number; posts: number; replies: number; reactions: number }
export interface TeamUsageReport { days: number; activeTeams: number; teams: TeamUsageRow[]; trend?: TeamUsageDay[] }

export interface NetworkSite { networkIp: string; networkRange: number; networkName: string; buildingName: string; city: string | null; country: string | null;
  insideCorp: boolean; publicIp: string | null }
/** Problems name a line: columns, address, range, name, flag, overlap (with the other line), too_many. */
export interface BuildingDataResult { networks: number; problems: { line: number; problem: string; otherLine: number | null }[] }

/** Meetings and calls across the organisation (T-1039); a meeting is named by its ID. */
export interface MonitoredCall { callId: string; meeting: boolean; meetingId: string | null; video: boolean; startedAt: string; endedAt: string | null; people: number;
  audioPoorMinutes: number; videoPoorMinutes: number }
export interface MonitoredCalls { calls: MonitoredCall[]; next: string | null; shares: { days: number; calls: number; withIssues: number }[] }
/** Causes: minutes over each threshold, by delay, loss, jitter, video. */
export interface MonitoredPerson { userId: string; displayName: string; guest: boolean; stretches: { joinedAt: string; leftAt: string | null }[]; minutes: number;
  audioPoorMinutes: number; videoPoorMinutes: number; causes: Record<string, number> }
export interface MonitoredFilter { userId?: string; issue?: string; kind?: string; meetingId?: string; from?: string; to?: string }

const query = (values: Record<string, string | undefined>) =>
  new URLSearchParams(Object.entries(values).filter((entry): entry is [string, string] => Boolean(entry[1]))).toString();
const period = (from: string, to: string) => `from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`;

export const reportsApi = {
  usage: (from: string, to: string) => request<UsageReport>("GET", `/api/v1/admin/reports/usage?${period(from, to)}`),
  usageCsvUrl: (from: string, to: string) => `${config().apiUrl}/api/v1/admin/reports/usage/export?${period(from, to)}`,
  teamUsage: (days: number) => request<TeamUsageReport>("GET", `/api/v1/admin/reports/team-usage?days=${days}`),
  teamUsageTrend: (teamId: string, days: number) => request<TeamUsageDay[]>("GET", `/api/v1/admin/reports/team-usage/${teamId}/trend?days=${days}`),
  teamUsageCsvUrl: (days: number) => `${config().apiUrl}/api/v1/admin/reports/team-usage/export?days=${days}`,
  callQuality: (from: string, to: string) =>
    request<CallQualitySummary>("GET", `/api/v1/admin/reports/call-quality?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`),
  callQualityOfCall: (callId: string) => request<CallQualityReport[]>("GET", `/api/v1/admin/reports/call-quality/calls/${callId}`),
  calls: (inProgress: boolean, filter: MonitoredFilter, before?: string) =>
    request<MonitoredCalls>("GET", `/api/v1/admin/reports/calls?${query({ inProgress: String(inProgress), ...filter, before })}`),
  call: (callId: string) => request<{ call: MonitoredCall; people: MonitoredPerson[] }>("GET", `/api/v1/admin/reports/calls/${callId}`),
  callsCsvUrl: (filter: MonitoredFilter) => `${config().apiUrl}/api/v1/admin/reports/calls/export?${query({ ...filter })}`,
  buildingData: () => request<NetworkSite[]>("GET", "/api/v1/admin/reports/building-data"),
  uploadBuildingData: (content: string) => request<BuildingDataResult>("PUT", "/api/v1/admin/reports/building-data", { content }),
};
