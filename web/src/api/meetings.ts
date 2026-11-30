import { request } from "./client";

/** Meeting answers as numbered by the server (spec §5 meeting.invitees). */
export const MeetingResponse = { None: 0, Accepted: 1, Tentative: 2, Declined: 3 } as const;

export interface MeetingInvitee {
  userId: string | null;
  email: string | null;
  displayName: string | null;
  required: boolean;
  response: number;
}

export interface Meeting {
  id: string;
  title: string;
  descriptionHtml: string | null;
  startAt: string;
  endAt: string;
  timeZone: string;
  recurrence: string | null;
  type: number;
  organizerId: string;
  conversationId: string;
  joinCode: string;
  sequence: number;
  cancelled: boolean;
  myResponse: number | null;
  invitees: MeetingInvitee[];
}

export interface MeetingInput {
  title: string;
  descriptionHtml: string | null;
  startAt: string;
  endAt: string;
  timeZone: string;
  recurrence: string | null;
  invitees: { userId?: string; email?: string; required: boolean }[];
}

/** Meeting options (T-148); enums as the server names them. */
export interface MeetingOptions {
  lobbyBypass: "Organizers" | "Invited" | "Organization" | "Everyone";
  presenters: "Organizers" | "Specific" | "Organization" | "Everyone";
  presenterIds: string[];
  attendeeMic: boolean;
  attendeeCamera: boolean;
  chat: "On" | "Off" | "InMeetingOnly";
  reactions: boolean;
  recordAutomatically: boolean;
  locked: boolean;
  hideAttendeeNames: boolean;
  allowForwarding: boolean;
}

/** A meeting by its join code, before joining (T-147). */
export interface MeetingLobby {
  id: string;
  title: string;
  startAt: string;
  endAt: string;
  timeZone: string;
  organizerName: string;
  cancelled: boolean;
  needsPasscode: boolean;
  conversationId: string | null;
}

export const meetingsApi = {
  byCode: (code: string) => request<MeetingLobby>("GET", `/api/v1/meetings/by-code/${encodeURIComponent(code)}`),
  /** Joins by code; the passcode only when not invited. Returns the meeting, whose chat holds its call. */
  join: (code: string, passcode: string | null) => request<Meeting>("POST", `/api/v1/meetings/by-code/${encodeURIComponent(code)}/join`, { passcode }),
  /** My meetings that overlap [from, to) (at most 62 days). */
  list: (from: Date, to: Date) =>
    request<Meeting[]>("GET", `/api/v1/meetings?from=${encodeURIComponent(from.toISOString())}&to=${encodeURIComponent(to.toISOString())}`),
  /** A new meeting and its passcode (shown once; only its hash is kept). */
  create: (input: MeetingInput) => request<{ meeting: Meeting; passcode: string }>("POST", "/api/v1/meetings", input),
  options: (id: string) => request<MeetingOptions>("GET", `/api/v1/meetings/${id}/options`),
  setOptions: (id: string, options: MeetingOptions) => request<MeetingOptions>("PUT", `/api/v1/meetings/${id}/options`, options),
  cancel: (id: string) => request<Meeting>("POST", `/api/v1/meetings/${id}/cancel`),
  respond: (id: string, response: number) => request<Meeting>("POST", `/api/v1/meetings/${id}/response`, { response }),
};
