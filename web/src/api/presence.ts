import { sessionHeaders } from "../auth/auth";
import { config } from "../config";
import { keepMyPresence } from "../presence/myPresence";

/** Availability as the API numbers it (spec 8.5). Offline as a chosen status is "Appear offline". */
export const Availability = { Available: 0, Busy: 1, DoNotDisturb: 2, BeRightBack: 3, Away: 4, Offline: 5 } as const;

/** Where someone works today (T-476), as the API numbers it. */
export const WorkLocation = { Office: 1, Remote: 2 } as const;

export interface Presence {
  userId: string;
  availability: number;
  message: string | null;
  showMessageWhenMessaging: boolean;
  outOfOffice: boolean;
  outOfOfficeMessage: string | null;
  /** Set by itself while they are in a room (T-101): "InACall" or "InAMeeting" (with Busy), "Presenting" while their shared
   * screen flows (with Do not disturb). */
  activity?: string | null;
  /** Where they work today (T-476), until the end of their day. */
  workLocation?: number | null;
  /** Now is outside their work hours (T-482). */
  outsideWorkHours?: boolean;
  /** When their next work hours start, while outside them (T-486). */
  workResumesAt?: string | null;
}

export interface MyPresence {
  presence: Presence;
  setStatus: number | null;
  setStatusUntil: string | null;
  messageUntil: string | null;
  outOfOfficeStart: string | null;
  outOfOfficeEnd: string | null;
  priorityAccess: string[];
  /** The priority people's names, by id. */
  priorityNames?: Record<string, string>;
  /** When today's work location ends (T-476). */
  workLocationUntil?: string | null;
  /** My usual week (T-479): seven locations or nulls, Sunday first, and the time zone it is read in. */
  workPlan?: (number | null)[] | null;
  workPlanTimeZone?: string | null;
  /** My work location is kept to myself (T-776). */
  hideWorkLocation?: boolean;
  /** My work hours (T-482): minutes after midnight, and the days as bits (Sunday bit 0). */
  workStartMinute?: number | null;
  workEndMinute?: number | null;
  workDays?: number | null;
  /** Different hours each day (T-490): start and end minute per day, Sunday first (14 numbers). */
  workHoursByDay?: number[] | null;
}

// Presence calls go out without the full API client: the shell and its heartbeat load early and on every page.
async function call<T>(method: string, path: string, body?: unknown): Promise<T> {
  const headers: Record<string, string> = { Accept: "application/json" };
  Object.assign(headers, sessionHeaders());
  if (body !== undefined) headers["Content-Type"] = "application/json";
  const response = await fetch(config().apiUrl + path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
  if (!response.ok) throw new Error(`http_${response.status}`);
  return ((await response.json()) as { data: T }).data;
}

/** Calls that answer with my own presence: the newest is kept for Do not disturb (T-891). */
const mine = (method: string, path: string, body?: unknown) => call<MyPresence>(method, path, body).then(keepMyPresence);

export const presenceApi = {
  get: (ids: string[]) => call<Presence[]>("GET", `/api/v1/presence?ids=${ids.join(",")}`),
  me: () => mine("GET", "/api/v1/presence/me"),
  heartbeat: (deviceId: string, active: boolean, platform?: string) => call<Presence>("POST", "/api/v1/presence/heartbeat", { deviceId, active, platform }),
  setStatus: (status: number | null, until: string | null = null) => mine("PUT", "/api/v1/presence/status", { status, until }),
  setMessage: (message: string | null, until: string | null, showWhenMessaging: boolean) =>
    mine("PUT", "/api/v1/presence/message", { message, until, showWhenMessaging }),
  setOutOfOffice: (start: string | null, end: string | null, message: string | null) =>
    mine("PUT", "/api/v1/presence/out-of-office", { start, end, message }),
  setWorkLocation: (location: number | null, until: string | null) => mine("PUT", "/api/v1/presence/work-location", { location, until }),
  setWorkPlan: (days: (number | null)[] | null, timeZone: string | null, shareLocation?: boolean) =>
    mine("PUT", "/api/v1/presence/work-plan", shareLocation === undefined ? { days, timeZone } : { days, timeZone, shareLocation }),
  setWorkHours: (startMinute: number | null, endMinute: number | null, days: number | null, timeZone: string | null, byDay?: number[] | null) =>
    mine("PUT", "/api/v1/presence/work-hours", byDay ? { startMinute, endMinute, days, timeZone, byDay } : { startMinute, endMinute, days, timeZone }),
  setPriority: (userIds: string[]) => mine("PUT", "/api/v1/presence/priority", { userIds }),
};
