import { request } from "./client";
import type { CallTicket } from "./calls";
import type { Meeting, MeetingRecap } from "./meetings";

export interface TownHallInput {
  title: string;
  descriptionHtml: string | null;
  startAt: string;
  endAt: string;
  timeZone: string;
  presenterIds: string[];
  /** People without an account may watch too (docs/00 D61). */
  public: boolean;
  /** The organisation finds it in Events › Discover (T-1042). */
  discoverable: boolean;
  /** One of my saved templates (T-920): its options and theme go on the event too. */
  templateId?: string;
  /** Copy one of my town halls (T-1016): its options, theme, external presenters and the other people invited go on the event too. */
  duplicateOf?: string;
}

/** Town halls (T-189, T-190): a view-only audience; attendees come in when an organiser starts it. */
export const townHallsApi = {
  create: (input: TownHallInput) => request<Meeting>("POST", "/api/v1/townhalls", input),
  start: (meetingId: string) => request<Meeting>("POST", `/api/v1/meetings/${meetingId}/townhall/start`),
  /** A ticket to watch the live town hall as its audience does (T-660): its own participant, not counted in the attendance. */
  preview: (meetingId: string) => request<CallTicket>("POST", `/api/v1/meetings/${meetingId}/townhall/preview`),
  /** Restarts a live town hall (T-658): attendees go back to wait for the start, organisers and presenters to the green room. */
  restart: (meetingId: string) => request<Meeting>("POST", `/api/v1/meetings/${meetingId}/townhall/restart`),
  /** Publishes one of its recordings to the people it was open to, or takes it back (T-1044); those who watched the event get a mail. */
  publishRecording: (meetingId: string, recordingId: string | null) => request<MeetingRecap>("PUT", `/api/v1/meetings/${meetingId}/townhall/recording`, { recordingId }),
  /** The event's group chat for organisers and presenters (T-497, webinars too); made on first use. */
  /** The town hall's polls for one of its attendees (T-811): they read none of its chat. */
  polls: (meetingId: string) => request<import("./polls").PollInfo[]>("GET", `/api/v1/meetings/${meetingId}/townhall/polls`),
  eventChat: (meetingId: string) => request<{ conversationId: string }>("POST", `/api/v1/meetings/${meetingId}/event-chat`),
};
