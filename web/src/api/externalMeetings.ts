import { request } from "./client";
import type { CallInfo } from "./calls";
import type { GuestChatMessage } from "./guest";

/** A meeting of another organisation the person is invited to (T-239); `meId` is the person there. Response: 0 none, 1 accepted,
 * 2 tentative, 3 declined. */
export interface ExternalMeeting { hostId: string; hostName: string; meetingId: string; title: string; startAt: string; endAt: string;
  timeZone: string; organizer: string; conversationId: string; response: number; meId: string;
  /** Its organiser's message request to me looked like impersonation and is unanswered (T-518): warned before joining. */
  scamSuspected?: boolean;
  /** It lasts whole days (T-1008). */
  allDay?: boolean }

// Everything but the list goes through the host organisation, named in a header.
const host = (m: ExternalMeeting) => ({ "X-BlueChat-Host": m.hostId });

export const externalMeetingsApi = {
  list: () => request<ExternalMeeting[]>("GET", "/api/v1/external-meetings"),
  respond: (m: ExternalMeeting, response: 1 | 2 | 3) => request<unknown>("POST", `/api/v1/meetings/${m.meetingId}/response`, { response }, host(m)),
  /** Starts the meeting's call, or joins the one going on. */
  join: (m: ExternalMeeting) => request<CallInfo>("POST", `/api/v1/chats/${m.conversationId}/calls`, { video: false }, host(m)),
  /** The meeting's chat: what is new or changed since `after`, and writing there. `place`: "calls/<id>" while I am in it (T-1015),
   * "meetings/<id>" once I accepted the invitation (T-1018). */
  chat: (hostId: string, place: string, after: number) =>
    request<{ messages: GuestChatMessage[]; cursor: number }>("GET", `/api/v1/${place}/outsider-chat?after=${after}`, undefined, { "X-BlueChat-Host": hostId }),
  say: (hostId: string, place: string, clientMessageId: string, text: string) =>
    request<GuestChatMessage>("POST", `/api/v1/${place}/outsider-chat`, { clientMessageId, text }, { "X-BlueChat-Host": hostId }),
};
