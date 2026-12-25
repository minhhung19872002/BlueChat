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
  /** One of my own templates (T-753), not the organisation's. */
  personal?: boolean;
}

/** The options a personal template keeps (T-753): those an organisation template may set, without the sensitivity label. */
export const PERSONAL_TEMPLATE_KEYS: (keyof MeetingOptions)[] = ["lobbyBypass", "lobbyAdmitters", "presenters", "attendeeMic", "attendeeCamera", "chat",
  "reactions", "raiseHands", "qaOff", "recordAutomatically", "recorders", "preventCopying", "watermarkVideo", "watermarkSharedContent", "hideAttendeeNames",
  "attendanceReport", "endToEndEncryption", "simultaneousSharing"];

/** "Save up to 40 personal templates in Teams." */
export const MAX_PERSONAL_TEMPLATES = 40;

export function personalValues(options: MeetingOptions): Partial<MeetingOptions> {
  const values: Partial<MeetingOptions> = {};
  for (const key of PERSONAL_TEMPLATE_KEYS) if (options[key] !== undefined && options[key] !== null) (values as Record<string, unknown>)[key] = options[key];
  return values;
}

export const meetingTemplatesApi = {
  /** The templates I may schedule with (my meeting policy may hide some, T-609); `all` for admins. */
  list: () => request<MeetingTemplate[]>("GET", "/api/v1/meeting-templates"),
  all: () => request<MeetingTemplate[]>("GET", "/api/v1/meeting-templates?all=true"),
  /** The template a meeting was scheduled with; null when none. */
  ofMeeting: (meetingId: string) => request<MeetingTemplate | null>("GET", `/api/v1/meetings/${meetingId}/template`),
  create: (template: Omit<MeetingTemplate, "id">) => request<MeetingTemplate>("POST", "/api/v1/admin/meeting-templates", template),
  remove: (id: string) => request<unknown>("DELETE", `/api/v1/admin/meeting-templates/${id}`),
  createPersonal: (name: string, description: string | null, values: Partial<MeetingOptions>) =>
    request<MeetingTemplate>("POST", "/api/v1/meeting-templates/personal", { name, description, values }),
  updatePersonal: (id: string, name: string, description: string | null, values: Partial<MeetingOptions>) =>
    request<MeetingTemplate>("PUT", `/api/v1/meeting-templates/personal/${id}`, { name, description, values }),
  removePersonal: (id: string) => request<unknown>("DELETE", `/api/v1/meeting-templates/personal/${id}`),
};
