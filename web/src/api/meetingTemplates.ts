import { request } from "./client";
import type { MeetingOptions } from "./meetings";

/** One of the organisation's meeting templates (T-608): option values, and which of them are locked or hidden from organisers. */
export interface MeetingTemplate {
  id: string;
  name: string;
  description: string | null;
  values: Partial<MeetingOptions>;
  locked: (keyof MeetingOptions)[];
  hidden: (keyof MeetingOptions)[];
}

export const meetingTemplatesApi = {
  /** The templates I may schedule with (my meeting policy may hide some, T-609); `all` for admins. */
  list: () => request<MeetingTemplate[]>("GET", "/api/v1/meeting-templates"),
  all: () => request<MeetingTemplate[]>("GET", "/api/v1/meeting-templates?all=true"),
  /** The template a meeting was scheduled with; null when none. */
  ofMeeting: (meetingId: string) => request<MeetingTemplate | null>("GET", `/api/v1/meetings/${meetingId}/template`),
  create: (template: Omit<MeetingTemplate, "id">) => request<MeetingTemplate>("POST", "/api/v1/admin/meeting-templates", template),
  remove: (id: string) => request<unknown>("DELETE", `/api/v1/admin/meeting-templates/${id}`),
};
