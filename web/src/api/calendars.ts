import { request } from "./client";
import type { Meeting, MeetingInput } from "./meetings";
import type { CalendarAccess } from "./types";

export interface SharedCalendar { userId: string; displayName: string; access: CalendarAccess }

/** One event of someone else's calendar, with only what they share with me (T-557). */
export interface SharedEvent {
  startAt: string;
  endAt: string;
  showAs: number;
  title: string | null;
  location: string | null;
  descriptionHtml: string | null;
  attendees: string[] | null;
  /** With "Can edit" or "Can delegate" (T-560). */
  meetingId?: string | null;
  ownerOrganizes?: boolean;
  ownerResponse?: number | null;
  occurrenceStart?: string | null;
  /** Who is invited, for whoever may edit the owner's meeting (T-581). */
  invitees?: { userId: string; name: string }[] | null;
  /** It lasts whole days (T-1008), dates in its time zone. */
  allDay?: boolean;
  timeZone?: string | null;
}

export const calendarsApi = {
  get: (ownerId: string) => request<SharedCalendar>("GET", `/api/v1/calendars/${ownerId}`),
  createMeeting: (ownerId: string, input: MeetingInput) => request<{ meeting: Meeting; passcode: string; link: string }>("POST", `/api/v1/calendars/${ownerId}/meetings`, input),
  updateMeeting: (ownerId: string, meetingId: string, change: { title: string; startAt: string; endAt: string; descriptionHtml?: string; addUserIds?: string[]; removeUserIds?: string[] }) =>
    request<Meeting>("PUT", `/api/v1/calendars/${ownerId}/meetings/${meetingId}`, change),
  cancelMeeting: (ownerId: string, meetingId: string) => request<Meeting>("POST", `/api/v1/calendars/${ownerId}/meetings/${meetingId}/cancel`),
  respond: (ownerId: string, meetingId: string, response: number) => request<Meeting>("POST", `/api/v1/calendars/${ownerId}/meetings/${meetingId}/response`, { response }),
  sharedWithMe: () => request<SharedCalendar[]>("GET", "/api/v1/calendars/shared-with-me"),
  events: (ownerId: string, from: Date, to: Date) => request<SharedEvent[]>("GET",
    `/api/v1/calendars/${ownerId}/events?from=${encodeURIComponent(from.toISOString())}&to=${encodeURIComponent(to.toISOString())}`),
};
