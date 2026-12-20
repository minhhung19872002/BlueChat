import { request } from "./client";
import type { MeetingOptions } from "./meetings";

/** What a sensitivity label sets on a meeting (T-607); a missing value leaves the option to the organiser. */
export interface MeetingLabelSettings {
  lobbyBypass?: MeetingOptions["lobbyBypass"] | null;
  presenters?: Exclude<MeetingOptions["presenters"], "Specific"> | null;
  recorders?: NonNullable<MeetingOptions["recorders"]> | null;
  recordAutomatically?: boolean | null;
  preventCopying?: boolean | null;
  watermark?: boolean | null;
  /** Enforces end-to-end encryption, even where the organiser's policy does not allow it (T-792). */
  endToEndEncryption?: boolean | null;
}

export interface MeetingLabel { id: string; name: string; description: string | null; default: boolean; settings: MeetingLabelSettings }

export const meetingLabelsApi = {
  list: () => request<MeetingLabel[]>("GET", "/api/v1/meeting-labels"),
  create: (label: { name: string; description: string | null; default: boolean; settings: MeetingLabelSettings }) =>
    request<MeetingLabel>("POST", "/api/v1/admin/meeting-labels", label),
  remove: (id: string) => request<unknown>("DELETE", `/api/v1/admin/meeting-labels/${id}`),
  /** The label a meeting's chat carries; null for none. */
  applied: (conversationId: string) => request<MeetingLabel | null>("GET", `/api/v1/chats/${conversationId}/meeting-label`),
};
