import { request } from "./client";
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
}

export const calendarsApi = {
  get: (ownerId: string) => request<SharedCalendar>("GET", `/api/v1/calendars/${ownerId}`),
  sharedWithMe: () => request<SharedCalendar[]>("GET", "/api/v1/calendars/shared-with-me"),
  events: (ownerId: string, from: Date, to: Date) => request<SharedEvent[]>("GET",
    `/api/v1/calendars/${ownerId}/events?from=${encodeURIComponent(from.toISOString())}&to=${encodeURIComponent(to.toISOString())}`),
};
