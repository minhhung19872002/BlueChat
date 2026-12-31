import i18n from "../i18n";
import { sessionHeaders } from "../auth/auth";
import { config } from "../config";
import { request } from "./client";
import { ApiError } from "./errors";
import type { Meeting } from "./meetings";

/** Registration states as numbered by the server (docs/00 D60). */
export const RegistrationStatus = { Registered: 0, Pending: 1, Waitlisted: 2, Rejected: 3, Cancelled: 4 } as const;

/** A registration question (T-648): a standard one (`preset`, label kept by the server) or a custom one as text, choices or yes/no. */
export interface WebinarQuestion { id: string; label: string; required: boolean; kind?: "choice" | "yesNo"; choices?: string[]; preset?: string;
  /** The text of the "Legal terms" standard question (T-661). */
  terms?: string }

export interface WebinarSettings {
  public: boolean;
  capacity: number | null;
  requireApproval: boolean;
  waitlist: boolean;
  questions: WebinarQuestion[];
  registrationOpen: boolean;
  /** When registration closes (T-649); absent: when the webinar ends. */
  registrationEndsAt?: string | null;
  /** When registration opens (T-650); absent: at once. */
  registrationStartsAt?: string | null;
  /** How many hours before the start the first reminder mail goes (T-653); absent: a day. */
  reminderHours?: number | null;
  /** The recording published to registrants (T-654). */
  recordingId?: string | null;
  /** "Enable attendee emails" (T-659): off, registrants get no mail; fixed once someone registered, always on for a public webinar. */
  attendeeMails?: boolean;
  /** When "Publish site" made the event page discoverable (T-860); null: a draft. Set by the server only. */
  publishedAt?: string | null;
  /** "Allow sharing to social media from event site" (T-867). */
  socialSharing?: boolean;
}

/** A presenter as the event site lists them (T-865). */
export interface SitePresenter { id: string; name: string; external: boolean; hidden: boolean; title?: string | null; bio?: string | null; photo?: boolean }

/** An external presenter (T-864) with their own join link. */
export interface ExternalPresenter { id: string; name: string; email: string; link: string | null }

/** Registration insights (T-870). */
export interface WebinarInsights {
  pageViews: number; registered: number; pending: number; waitlisted: number; rejected: number; cancelled: number; attended: number;
  /** Sign-ups per day in the event's time zone (T-876); `date` is yyyy-mm-dd. */
  daily?: { date: string; registrations: number }[];
}

/** A published webinar of my organisation to discover (T-863). */
export interface DiscoverableEvent { meetingId: string; title: string; startAt: string; endAt: string; joinCode: string; organizerName: string;
  /** 4 a webinar, 5 a town hall (T-1042); `live`: a town hall that has started. */
  type: number; descriptionHtml: string | null; live: boolean;
  /** Where my registration stands (RegistrationStatus), if I have one (T-1043). */
  myRegistration?: number | null;
  /** A past town hall's published recording (T-1044). */
  recordingId?: string | null;
  registrationOpen: boolean }

/** One of my saved event templates (T-862): an event's details and settings without its date and time. `settings` is a webinar's,
 * `townHallPublic` a town hall's (T-920: may people without an account watch); the other one is null. */
export interface EventTemplate { id: string; name: string; description: string | null; title: string; descriptionHtml: string | null; minutes: number;
  presenters: { userId: string; displayName: string }[]; settings: WebinarSettings | null; townHallPublic?: boolean | null }

/** An organiser's wording of one registrant mail kind (T-655): a subject in place of the usual one, a message above the details. */
export interface WebinarMailTemplate { subject?: string | null; body?: string | null;
  /** The sender's name shown instead of the service's (T-875). */
  senderName?: string | null }

/** What the registration page shows (anyone with the link for a public webinar). */
export interface WebinarPage {
  code: string;
  title: string;
  descriptionHtml: string | null;
  startAt: string;
  endAt: string;
  timeZone: string;
  organizerName: string;
  public: boolean;
  registrationOpen: boolean;
  seatsLeft: number | null;
  questions: WebinarQuestion[];
  cancelled: boolean;
  /** The event's theming (T-337). */
  theming?: EventTheming | null;
  /** Registration opens later, at this time (T-650). */
  registrationOpensAt?: string | null;
  /** A recording is published to registrants (T-654): their own link opens it. */
  recording?: boolean;
  /** Not published yet (T-860): only its organiser sees the page ("View draft"). */
  draft?: boolean;
  /** Share buttons after registering (T-867): a public webinar whose organiser allows it. */
  socialSharing?: boolean;
  /** The presenters shown on the event site (T-865), in the organiser's order. */
  presenters?: { id: string; name: string; title: string | null; bio: string | null; photo: boolean }[];
}

/** An event's banner, logo and theme colour (T-337); file ids only in the organisers' view. */
export interface EventTheming {
  themeColor: string | null;
  banner: boolean;
  logo: boolean;
  bannerFileId?: string | null;
  logoFileId?: string | null;
}

export interface WebinarRegistration {
  id: string;
  name: string;
  email: string;
  status: number;
  registeredAt: string;
  answers: Record<string, string>;
  /** Time in the webinar all told (T-188); null if they never came. */
  attendedSeconds: number | null;
}

export interface WebinarInput {
  title: string;
  descriptionHtml: string | null;
  startAt: string;
  endAt: string;
  timeZone: string;
  presenterIds: string[];
  settings: WebinarSettings;
  /** False saves a draft, published later with "Publish site" (T-860); absent: published at once. */
  publish?: boolean;
}

/**
 * The public part (registration page, registering, cancelling) works with or without a session: a 401 here means
 * "sign in to register for this private webinar", not a lost session, so it does not go through `request`.
 */
async function open<T>(method: string, path: string, body?: unknown): Promise<T> {
  const headers: Record<string, string> = { Accept: "application/json", "Accept-Language": i18n.language || "en", ...sessionHeaders() };
  if (body !== undefined) headers["Content-Type"] = "application/json";
  const res = await fetch(config().apiUrl + path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
  const json = (await res.json().catch(() => null)) as { data?: T; code?: string; title?: string } | null;
  if (!res.ok || json?.data === undefined) throw new ApiError(res.status, json?.code ?? `http_${res.status}`, json?.title ?? res.statusText);
  return json.data;
}

const code = (c: string) => encodeURIComponent(c);

export const webinarsApi = {
  /** `view`: the page is being opened, not refreshed (counted for the organiser's insights, T-870). */
  page: (c: string, view = false) => open<WebinarPage>("GET", `/api/v1/webinars/${code(c)}${view ? "?view=true" : ""}`),
  /** Registration insights (T-870). */
  insights: (meetingId: string) => request<WebinarInsights>("GET", `/api/v1/meetings/${meetingId}/webinar/insights`),
  /** Where an event's banner or logo is served (T-337), for anyone with the code. */
  imageUrl: (c: string, image: "banner" | "logo") => `${config().apiUrl}/api/v1/events/${code(c)}/${image}`,
  theming: (meetingId: string) => request<EventTheming>("GET", `/api/v1/meetings/${meetingId}/theming`),
  saveTheming: (meetingId: string, theming: { bannerFileId: string | null; logoFileId: string | null; themeColor: string | null }) =>
    request<EventTheming>("PUT", `/api/v1/meetings/${meetingId}/theming`, theming),
  register: (c: string, name: string | null, email: string | null, answers: Record<string, string>) =>
    open<number>("POST", `/api/v1/webinars/${code(c)}/register`, { name, email, answers }),
  cancel: (c: string, token: string) => open<boolean>("POST", `/api/v1/webinars/${code(c)}/cancel`, { token }),
  /** The published recording for a registrant's own link, and its files (T-654). */
  recordingUrl: (c: string, token: string) => `/api/v1/webinars/${code(c)}/recording?t=${encodeURIComponent(token)}`,
  recordingFileUrl: (c: string, token: string, file: string) =>
    `/api/v1/webinars/${code(c)}/recording/files/${encodeURIComponent(file)}?t=${encodeURIComponent(token)}`,
  /** The organiser's wording of registrant mails (T-655), by kind. */
  mails: (meetingId: string) => request<Record<string, WebinarMailTemplate>>("GET", `/api/v1/meetings/${meetingId}/webinar/mails`),
  saveMails: (meetingId: string, templates: Record<string, WebinarMailTemplate>) =>
    request<Record<string, WebinarMailTemplate>>("PUT", `/api/v1/meetings/${meetingId}/webinar/mails`, templates),
  publishRecording: (meetingId: string, recordingId: string | null) =>
    request<WebinarSettings>("PUT", `/api/v1/meetings/${meetingId}/webinar/recording`, { recordingId }),

  create: (input: WebinarInput) => request<Meeting>("POST", "/api/v1/webinars", input),
  settings: (meetingId: string) => request<WebinarSettings>("GET", `/api/v1/meetings/${meetingId}/webinar`),
  saveSettings: (meetingId: string, settings: WebinarSettings) => request<WebinarSettings>("PUT", `/api/v1/meetings/${meetingId}/webinar`, settings),
  /** Presenters on the event site (T-865). */
  sitePresenters: (meetingId: string) => request<SitePresenter[]>("GET", `/api/v1/meetings/${meetingId}/webinar/site-presenters`),
  /** A presenter's bio (T-868); a photo is an image uploaded to the event's chat, null to take it off, the same id to keep it. */
  savePresenterBio: (meetingId: string, presenterId: string, bio: { title: string; bio: string; photoFileId: string | null; keepPhoto: boolean }) =>
    request<SitePresenter[]>("PUT", `/api/v1/meetings/${meetingId}/webinar/site-presenters/${presenterId}/bio`, bio),
  presenterPhotoUrl: (code: string, presenterId: string) => `/api/v1/events/${encodeURIComponent(code)}/presenters/${presenterId}/photo`,
  saveSitePresenters: (meetingId: string, order: string[], hidden: string[]) =>
    request<SitePresenter[]>("PUT", `/api/v1/meetings/${meetingId}/webinar/site-presenters`, { order, hidden }),
  /** External presenters (T-864). */
  externalPresenters: (meetingId: string) => request<ExternalPresenter[]>("GET", `/api/v1/meetings/${meetingId}/webinar/external-presenters`),
  addExternalPresenter: (meetingId: string, name: string, email: string) =>
    request<ExternalPresenter>("POST", `/api/v1/meetings/${meetingId}/webinar/external-presenters`, { name, email }),
  renewExternalPresenterLink: (meetingId: string, id: string) =>
    request<ExternalPresenter>("POST", `/api/v1/meetings/${meetingId}/webinar/external-presenters/${id}/link`),
  removeExternalPresenter: async (meetingId: string, id: string) => {
    await request<unknown>("DELETE", `/api/v1/meetings/${meetingId}/webinar/external-presenters/${id}`);
  },
  /** The Events app's Discover tab (T-863). */
  discover: () => request<DiscoverableEvent[]>("GET", "/api/v1/events/discover"),
  /** Past town halls of my organisation whose recording is published (T-1044). */
  discoverPast: () => request<DiscoverableEvent[]>("GET", "/api/v1/events/discover?past=true"),
  /** My saved event templates (T-862). */
  templates: () => request<EventTemplate[]>("GET", "/api/v1/me/event-templates"),
  saveTemplate: (meetingId: string, name: string, description: string, townHall = false, replaceId: string | null = null) =>
    request<EventTemplate>("POST", `/api/v1/meetings/${meetingId}/${townHall ? "townhall" : "webinar"}/template`, { name, description: description.trim() || null, replaceId }),
  removeTemplate: async (id: string) => { await request<unknown>("DELETE", `/api/v1/me/event-templates/${id}`); },
  /** "Duplicate" (T-861): a new draft webinar with the same details, presenters and settings. */
  duplicate: (meetingId: string) => request<Meeting>("POST", `/api/v1/meetings/${meetingId}/webinar/duplicate`),
  /** "Publish site" (T-860). */
  publish: (meetingId: string) => request<WebinarSettings>("POST", `/api/v1/meetings/${meetingId}/webinar/publish`),
  registrations: (meetingId: string) => request<WebinarRegistration[]>("GET", `/api/v1/meetings/${meetingId}/webinar/registrations`),
  answer: (meetingId: string, registrationId: string, status: number) =>
    request<WebinarRegistration>("PUT", `/api/v1/meetings/${meetingId}/webinar/registrations/${registrationId}`, { status }),
  /** The registrations as CSV (T-188). */
  exportCsv: async (meetingId: string): Promise<Blob> => {
    const res = await fetch(`${config().apiUrl}/api/v1/meetings/${meetingId}/webinar/registrations/export`, { headers: { Accept: "text/csv", ...sessionHeaders() } });
    if (!res.ok) throw new ApiError(res.status, `http_${res.status}`, res.statusText);
    return res.blob();
  },
};

/** The page people register on (and, with their secret, join from). */
export const webinarLink = (joinCode: string) => `${window.location.origin}/webinar/${joinCode}`;
