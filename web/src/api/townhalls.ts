import { request } from "./client";
import type { Meeting } from "./meetings";

export interface TownHallInput {
  title: string;
  descriptionHtml: string | null;
  startAt: string;
  endAt: string;
  timeZone: string;
  presenterIds: string[];
  /** People without an account may watch too (docs/00 D61). */
  public: boolean;
}

/** Town halls (T-189, T-190): a view-only audience; attendees come in when an organiser starts it. */
export const townHallsApi = {
  create: (input: TownHallInput) => request<Meeting>("POST", "/api/v1/townhalls", input),
  start: (meetingId: string) => request<Meeting>("POST", `/api/v1/meetings/${meetingId}/townhall/start`),
};
