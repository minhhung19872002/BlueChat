import { sessionHeaders } from "../auth/auth";
import { config } from "../config";
import { request } from "./client";
import { ApiError } from "./errors";

/** Meeting answers as numbered by the server (spec §5 meeting.invitees). */
export const MeetingResponse = { None: 0, Accepted: 1, Tentative: 2, Declined: 3, Follow: 4 } as const;

export interface MeetingInvitee {
  userId: string | null;
  email: string | null;
  displayName: string | null;
  required: boolean;
  response: number;
  /** The other time they propose (T-1007): told to the organiser and themselves. */
  proposedStartAt?: string | null;
  proposedEndAt?: string | null;
  /** Invited to this occurrence of a series alone (T-747, T-960). */
  onlyOccurrence?: string | null;
  /** The other single occurrences they are invited to (T-1014). */
  alsoOccurrences?: string[] | null;
}

/** When one person is taken (T-347): busy (0) or tentative (1), times only; and the time zone they set, if any (T-983). */
export interface PersonAvailability { userId: string; busy: { startAt: string; endAt: string; kind: number }[]; timeZone?: string | null }

/** One past meeting in the recaps list (T-346). */
export interface MeetingRecapItem { meetingId: string; title: string; type: number; organizerId: string; lastMetAt: string; attended: boolean;
  hasRecording: boolean; hasNotes: boolean; followed?: boolean }

/** The colour categories a person files meetings under (T-727), as the server knows them. */
export const MEETING_CATEGORIES = ["red", "orange", "yellow", "green", "blue", "purple"] as const;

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
  organizerName?: string | null;
  conversationId: string;
  joinCode: string;
  sequence: number;
  cancelled: boolean;
  myResponse: number | null;
  invitees: MeetingInvitee[];
  /** For one occurrence of a recurring meeting: when the rule puts it (its identity, also once moved). */
  occurrenceStart?: string | null;
  /** A town hall's start (T-189): until then attendees wait. */
  eventStartedAt?: string | null;
  /** "Enable Green room" (T-600): organisers and presenters gather first; attendees wait until one of them starts the meeting. */
  greenRoom?: boolean;
  /** "Manage what attendees see" (T-601): attendees see only who and what is brought on screen. */
  managesAttendeeView?: boolean;
  /** A channel meeting's team and channel: its chat is the post's thread (BUG-120). */
  teamId?: string | null;
  channelId?: string | null;
  /** My own "Show as" (T-349): 0 busy, 1 free, 2 tentative, 3 out of office. */
  myShowAs?: number;
  /** Minutes before it starts that I am reminded of it (T-1005), -1 for never; null as my settings say. */
  myReminder?: number | null;
  /** My own colour categories for this meeting (T-727), in palette order. */
  myCategories?: string[];
  /** Only this occurrence is cancelled, not the whole series (T-457). */
  occurrenceCancelled?: boolean;
  /** A webinar or town hall I run or present in: its event group chat is open to me (T-497). */
  eventStaff?: boolean;
  /** This webinar's or town hall's published recording (T-1044). */
  publishedRecordingId?: string | null;
  /** I registered for this webinar and have a seat (T-1043). */
  registered?: boolean;
  /** A webinar not published yet (T-860): its organiser's draft. */
  eventDraft?: boolean;
  /** The organisation's room it booked (T-511). */
  roomId?: string | null;
  roomName?: string | null;
  /** The room is released when nobody checked in this many minutes after the start; RoomCheckInState of this time (T-1049). */
  roomReleaseMinutes?: number | null;
  roomCheckIn?: number | null;
  /** Where people meet, as the organiser wrote it (T-1006). */
  location?: string | null;
  /** Invitees may propose another time with their answer (T-1007). */
  timeProposals?: boolean;
  /** It lasts whole days (T-1008): the dates of its start and end in its own time zone. */
  allDay?: boolean;
}

/** One of the organisation's meeting rooms (T-511); `available` when asked for a time: whether no other meeting books it then. */
export interface BookableRoom { id: string; name: string; building: string | null; capacity: number | null; available?: boolean | null; releaseAfterMinutes?: number | null }

export interface MeetingInput {
  title: string;
  descriptionHtml: string | null;
  startAt: string;
  endAt: string;
  timeZone: string;
  recurrence: string | null;
  /** Whole days (T-1008): those the start and the end fall on in the time zone. */
  allDay?: boolean;
  invitees: { userId?: string; email?: string; required: boolean; wholeSeries?: boolean }[];
  /** A channel meeting (T-142): posted in this channel, its thread is the meeting's chat. */
  teamId?: string;
  channelId?: string;
  /** Everyone in the channel is invited in person too (T-1027). */
  inviteChannel?: boolean;
  /** The meeting template to schedule with (T-608). */
  templateId?: string;
  /** The sensitivity label to schedule with (T-610). */
  labelId?: string;
  /** Meet now from the calendar (T-622). */
  instant?: boolean;
  /** The agenda (T-991): the meeting's shared notes, saved with it; when changing a meeting, with the version of the notes it was written from. */
  agendaHtml?: string;
  agendaVersion?: number;
  /** Where people meet (T-1006); when changing a meeting, empty takes it away. */
  location?: string;
}

/** Meeting options (T-148); enums as the server names them. */
export interface MeetingOptions {
  lobbyBypass: "Organizers" | "Invited" | "Organization" | "Everyone";
  /** Who lets people in from the lobby (T-368); older meetings may not say: presenters too. */
  lobbyAdmitters?: "OrganizersAndPresenters" | "Organizers";
  /** Nobody waits in the lobby: whoever cannot bypass it is turned away (T-370). */
  rejectLobby?: boolean;
  /** A webinar's registrants with their own link go straight in (T-651). */
  registrantsBypassLobby?: boolean;
  /** Who may start the recording (T-371); older meetings may not say: organisers and presenters. */
  recorders?: "OrganizersAndPresenters" | "Organizers" | "NoOne";
  /** Who watches the recordings (T-372); older meetings may not say: everyone of the meeting. */
  recordingAccess?: "Everyone" | "Organizers" | "Specific";
  recordingViewerIds?: string[];
  presenters: "Organizers" | "Specific" | "Organization" | "Everyone";
  presenterIds: string[];
  /** The organisation finds this webinar or town hall in Events › Discover (T-1042); not chosen yet: a webinar yes, a town hall no. */
  discoverable?: boolean | null;
  attendeeMic: boolean;
  attendeeCamera: boolean;
  chat: "On" | "Off" | "InMeetingOnly";
  reactions: boolean;
  /** "Allow raise hands" (T-704); absent means on. */
  raiseHands?: boolean;
  /** Two people may share their screens at the same time (T-959); absent means on. */
  simultaneousSharing?: boolean;
  recordAutomatically: boolean;
  locked: boolean;
  hideAttendeeNames: boolean;
  /** Prevent screen captures (T-592). */
  preventScreenCapture?: boolean;
  /** "End-to-end encryption" (T-791): at most 200 people; no recording, breakout rooms, real-time text or guests. */
  endToEndEncryption?: boolean;
  /** "Provide CART captions" (T-793): a link for a captioner, whose captions people in the meeting can turn on. */
  cartCaptions?: boolean;
  /** Turn off copying and forwarding of the meeting chat (T-595). */
  preventCopying?: boolean;
  /** Watermarks (T-596): the viewer's address over shared content, and over everyone's video. */
  watermarkSharedContent?: boolean;
  watermarkVideo?: boolean;
  /** Language interpretation (T-597): interpreters among the invitees, each from one language into another. */
  interpretation?: boolean;
  /** The green room (T-600), with "Who can present" set to specific people or only organisers. */
  greenRoom?: boolean;
  /** "Manage what attendees see" in a scheduled meeting (T-601), with specific presenters. */
  manageAttendeeView?: boolean;
  /** "Show meeting info on join screen" (T-604). */
  showJoinInfo?: boolean;
  /** "Require unverified participants to verify their info before joining" (T-605). */
  verifyGuests?: boolean;
  /** "Meeting theme" (T-606): on by default; `themeId` null applies the organisation's first theme. */
  theme?: boolean;
  themeId?: string | null;
  /** The meeting's sensitivity label (T-607): the options it sets are locked. */
  labelId?: string | null;
  /** The template the meeting was scheduled with (T-608); the options it locks or hides are not the organiser's. */
  templateId?: string | null;
  interpreters?: { userId: string; from: string; to: string }[];
  allowForwarding: boolean;
  /** Invitees may forward the meeting to others (T-458). */
  allowInviteForwarding?: boolean;
  /** Invitees may propose another time (T-1007). */
  allowTimeProposals?: boolean;
  /** The organisers get an attendance report (T-369); older meetings may not say: on. */
  attendanceReport?: boolean;
  /** Q&A questions wait for the organiser (T-172). */
  qaModerated: boolean;
  /** Presenters manage the Q&A too (T-172). */
  qaPresentersManage?: boolean;
  /** People may ask anonymously (T-172, "Anonymous posts"). */
  qaAnonymousPosts?: boolean;
  /** People may reply anonymously (T-1021, "Anonymous comments"). */
  qaAnonymousComments?: boolean;
  /** The organiser turned the Q&A off: only those who manage it still use it; nothing is deleted (T-172). */
  qaOff?: boolean;
  /** Only those who manage the Q&A reply (T-656). */
  qaRepliesOff?: boolean;
  /** Only those who manage the Q&A post questions (T-657). */
  qaQuestionsOff?: boolean;
  /** Only those who manage the Q&A vote and react (T-874). */
  qaVotesOff?: boolean;
  /** "Let people edit their display name" (T-664): only where the organiser's meeting policy allows it. */
  letPeopleEditName?: boolean;
  /** Co-organisers (T-152): invitees of the organisation, at most 10; only the organiser changes the list. */
  coOrganizerIds: string[];
  /** Who controls a town hall's production tools — starts and ends it (T-334). */
  productionControl?: "Organizers" | "Presenters" | "Specific";
  /** "Manage what attendees see" (T-334): changes go live at once, are queued for a preview first, or the tools are off. */
  attendeeView?: "On" | "Off" | "Preview";
  /** A town hall's attendee chat (T-647). */
  attendeeChat?: boolean;
  /** With "Specific": people of the town hall who control it. */
  producerIds?: string[];
}

export const QuestionState = { Pending: 0, Published: 1, Dismissed: 2 } as const;

export interface MeetingQuestion {
  id: string;
  authorId: string;
  /** Empty when the meeting hides attendee names. */
  authorName: string;
  text: string;
  state: number;
  answered: boolean;
  votes: number;
  votedByMe: boolean;
  askedAt: string;
  /** Written answers, oldest first (T-172). */
  replies?: MeetingQuestionReply[];
  /** Asked anonymously: nobody is named, organisers included. */
  anonymous?: boolean;
  /** The user asked it. */
  mine?: boolean;
  /** Emojis on it (T-873), in the order first used. */
  reactions?: { emoji: string; count: number; mine: boolean }[];
  /** Out of the feed, in the archived one (T-1021): only those who manage the Q&A get these. */
  archived?: boolean;
}

/** A written answer; "as Organizer" (or a hidden name) carries no person. `private`: written while the question waited for review (T-1021). */
export interface MeetingQuestionReply {
  id: string; authorId: string; authorName: string; asOrganizer: boolean; text: string; repliedAt: string; private?: boolean; anonymous?: boolean; mine?: boolean;
}

/** How to share a meeting (T-1000): the link carries its secret for those who may share it; the passcode is its organisers'. */
export interface MeetingJoinInfo { joinCode: string; link: string; passcode: string | null; canRenew: boolean }

/** A meeting by its join code, before joining (T-147). */
export interface MeetingLobby {
  id: string;
  title: string;
  startAt: string;
  endAt: string;
  timeZone: string;
  allDay?: boolean;
  organizerName: string;
  cancelled: boolean;
  /** Its link no longer works (T-897). */
  expired?: boolean;
  needsPasscode: boolean;
  conversationId: string | null;
  /** "Show meeting info on join screen" (T-604): how many are in now and whether the organiser is; null when the option is off. */
  peopleIn?: number | null;
  organizerIn?: boolean | null;
}

/** Breakout rooms (T-168–T-170): every room for those who run the meeting, my own for everyone else. */
export interface BreakoutRoom {
  id: string;
  number: number;
  name: string;
  conversationId: string;
  open: boolean;
  closesAt: string | null;
  people: { userId: string; displayName: string }[];
}

export interface BreakoutState { meetingId: string; mainConversationId: string; rooms: BreakoutRoom[]; myRoomId: string | null; selfSelect?: boolean;
  /** False when the organiser's meeting policy turns breakout rooms off (T-615). */
  allowed?: boolean;
  /** "Automatically move people to rooms" (T-713); off, people are asked to join and to come back. */
  autoMove?: boolean;
  /** I run the rooms (an organiser or a breakout room manager), I am in control of them now, who took control, the managers (T-714). */
  manages?: boolean; inControl?: boolean; controller?: { userId: string; displayName: string } | null;
  managers?: { userId: string; displayName: string }[];
  /** For the organisers: the invited presenters, whom they may make managers before the meeting too (T-976). */
  presenters?: { userId: string; displayName: string }[] }

/** Each time a meeting met (one call of its chat), for picking an attendance report (T-176). */
export interface MeetingRoom { callId: string; startedAt: string; endedAt: string | null; people: number }

export interface Attendee {
  userId: string;
  displayName: string;
  /** Turned "Identify me in attendance reports" off (T-705): no name or email. */
  hidden?: boolean;
  email: string | null;
  role: number | null;
  firstJoin: string | null;
  lastLeave: string | null;
  seconds: number;
  stretches: { joinedAt: string; leftAt: string | null }[];
  /** The breakout rooms they entered, when, and until when (T-716). */
  rooms?: { room: string; joinedAt: string; leftAt: string | null }[] | null;
  /** Their answer to recording consent (T-769); null never asked. */
  recordingConsent?: boolean | null;
}

/** After a meeting (T-177). */
export interface MeetingRecap {
  meetingId: string;
  title: string;
  conversationId: string;
  rooms: { callId: string; startedAt: string; endedAt: string | null; people: number }[];
  chatMessages: number;
  notes: { html: string; text: string; version: number } | null;
  questions: number;
  answeredQuestions: number;
  polls: { id: string; messageId: string; question: string; closed: boolean }[];
  canSeeAttendance: boolean;
  /** Recordings of the meeting (T-174); status as numbered by the server (2 ready, 4 expired). */
  recordings?: { id: string; callId: string; status: number; startedAt: string; durationMs: number; expiresAt: string | null }[];
  /** More times it met than listed (T-880). */
  moreRooms?: boolean;
  /** A town hall's recording published to the people it was open to, and whether I may publish one (T-1044). */
  publishedRecordingId?: string | null;
  publishesRecording?: boolean;
}

export interface AttendanceReport { callId: string; meetingId: string; title: string; startedAt: string; endedAt: string | null; people: Attendee[];
  /** The organiser's events policy shows only who came (T-667): no times, durations or roles. */
  identityOnly?: boolean }

export const meetingsApi = {
  get: (id: string) => request<Meeting>("GET", `/api/v1/meetings/${id}`),
  questions: (id: string) => request<MeetingQuestion[]>("GET", `/api/v1/meetings/${id}/questions`),
  ask: (id: string, text: string, anonymous = false) => request<MeetingQuestion>("POST", `/api/v1/meetings/${id}/questions`, { text, anonymous }),
  reply: (questionId: string, text: string, asOrganizer: boolean, anonymous = false) =>
    request<MeetingQuestion>("POST", `/api/v1/meetings/questions/${questionId}/replies`, { text, asOrganizer, anonymous }),
  /** Every question in the feed goes to the archive (T-1021). */
  archiveQuestions: (id: string) => request<MeetingQuestion[]>("POST", `/api/v1/meetings/${id}/questions/archive`),
  vote: (questionId: string, on: boolean) => request<MeetingQuestion>("PUT", `/api/v1/meetings/questions/${questionId}/vote`, { on }),
  reactToQuestion: (questionId: string, emoji: string, on: boolean) =>
    request<MeetingQuestion>("PUT", `/api/v1/meetings/questions/${questionId}/reaction`, { emoji, on }),
  moderateQuestion: (questionId: string, action: "Publish" | "Dismiss" | "Answered" | "Reopen" | "Archive" | "Unarchive") =>
    request<MeetingQuestion>("POST", `/api/v1/meetings/questions/${questionId}/moderate`, { action }),
  /** `rooms`: how many of the latest times it met to list (T-880, "Load more meetings"). */
  recap: (id: string, rooms?: number) => request<MeetingRecap>("GET", `/api/v1/meetings/${id}/recap${rooms ? `?rooms=${rooms}` : ""}`),
  /** My own "Show as" for a meeting (T-349). */
  setReminder: (id: string, minutes: number | null) => request<Meeting>("PUT", `/api/v1/meetings/${id}/reminder`, { minutes }),
  setShowAs: (id: string, showAs: number) => request<Meeting>("PUT", `/api/v1/meetings/${id}/show-as`, { showAs }),
  setCategories: (id: string, categories: string[]) => request<Meeting>("PUT", `/api/v1/meetings/${id}/categories`, { categories }),
  /** The organisation's rooms (T-511); with a time, whether each is free then (the meeting being edited aside). */
  bookableRooms: (from?: string, to?: string, meetingId?: string) => request<BookableRoom[]>("GET", "/api/v1/meeting-rooms"
    + (from && to ? `?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}${meetingId ? `&meetingId=${meetingId}` : ""}` : "")),
  /** Books a room for a meeting, or frees it (null); refused with `meeting_room_busy` while another meeting has it. */
  setRoom: (id: string, roomId: string | null) => request<Meeting>("PUT", `/api/v1/meetings/${id}/room`, { roomId }),
  /** Someone is in the room of the time the meeting takes place at `startAt` (T-1049). */
  checkInToRoom: (id: string, startAt: string) => request<Meeting>("POST", `/api/v1/meetings/${id}/room/check-in`, { startAt }),
  setRoomRelease: (id: string, afterMinutes: number | null) => request<BookableRoom>("PUT", `/api/v1/admin/meeting-rooms/${id}/release`, { afterMinutes }),
  addRoom: (room: { name: string; building: string | null; capacity: number | null }) => request<BookableRoom>("POST", "/api/v1/admin/meeting-rooms", room),
  removeRoom: (id: string) => request<unknown>("DELETE", `/api/v1/admin/meeting-rooms/${id}`),
  /** When people are busy (0), tentative (1) or out of office (2) in a period, for the scheduler of a new meeting (T-347): times only. */
  availability: (userIds: string[], from: string, to: string, except?: string) =>
    request<PersonAvailability[]>("POST", "/api/v1/meetings/availability", { userIds, from, to, ...(except ? { except } : {}) }),
  /** My past meetings with their recaps, newest first (T-346). */
  recaps: ({ q, attended, recorded, missed = false, followed = false }: { q: string; attended: boolean; recorded: boolean; missed?: boolean;
    followed?: boolean }) => request<MeetingRecapItem[]>("GET",
    `/api/v1/meetings/recaps?q=${encodeURIComponent(q)}&attended=${attended}&recorded=${recorded}&missed=${missed}&followed=${followed}`),
  /** "Share" the recap with people (T-881): how many were new. */
  shareRecap: (id: string, userIds: string[]) => request<number>("POST", `/api/v1/meetings/${id}/recap/shares`, { userIds }),
  /** Who the recap is shared with, and taking it back from one person or (null) everyone (T-921), for its organisers. */
  recapShares: (id: string) => request<{ userId: string; displayName: string }[]>("GET", `/api/v1/meetings/${id}/recap/shares`),
  stopSharingRecap: (id: string, userId: string | null) =>
    request<{ userId: string; displayName: string }[]>("DELETE", `/api/v1/meetings/${id}/recap/shares${userId ? `/${userId}` : ""}`),
  /** "Request access" to a recap (T-882). */
  requestRecapAccess: (id: string) => request<boolean>("POST", `/api/v1/meetings/${id}/recap/access-requests`),
  /** Who asked for the recap (T-882), for its organisers. */
  recapAccessRequests: (id: string) => request<RecapAccessRequest[]>("GET", `/api/v1/meetings/${id}/recap/access-requests`),
  answerRecapAccess: (id: string, userId: string, approve: boolean) =>
    request<boolean>("POST", `/api/v1/meetings/${id}/recap/access-requests/${userId}`, { approve }),
  /** "Delete recap content" (T-340): the recordings and notes, for organisers; how many parts went. */
  deleteRecap: (id: string) => request<number>("DELETE", `/api/v1/meetings/${id}/recap`),
  /** The meeting's notes (T-173), written together; a save names the version it started from. */
  notes: (id: string) => request<import("./types").ChannelNote>("GET", `/api/v1/meetings/${id}/notes`),
  saveNotes: (id: string, html: string, baseVersion: number) =>
    request<import("./types").ChannelNote>("PUT", `/api/v1/meetings/${id}/notes`, { html, baseVersion }),
  /** Who can be mentioned in the notes: the people who can open them (T-982). */
  notePeople: (id: string) => request<{ userId: string; displayName: string }[]>("GET", `/api/v1/meetings/${id}/notes/people`),
  /** Ticks or clears one checklist item, on the notes as they are now (T-982). */
  checkNoteItem: (id: string, itemId: string, checked: boolean) =>
    request<import("./types").ChannelNote>("PUT", `/api/v1/meetings/${id}/notes/items/${itemId}`, { checked }),
  breakouts: (id: string) => request<BreakoutState>("GET", `/api/v1/meetings/${id}/breakouts`),
  createBreakouts: (id: string, count: number, automatic: boolean, selfSelect = false) =>
    request<BreakoutState>("POST", `/api/v1/meetings/${id}/breakouts`, { count, automatic, selfSelect }),
  /** Join or switch to an open room by oneself, or back to the main meeting (null), when people choose (T-168). */
  chooseBreakout: (id: string, roomId: string | null) => request<BreakoutState>("PUT", `/api/v1/meetings/${id}/breakouts/mine`, { roomId }),
  assignBreakout: (id: string, userId: string, roomId: string | null) =>
    request<BreakoutState>("PUT", `/api/v1/meetings/${id}/breakouts/assignments`, { userId, roomId }),
  /** At random: everyone, or only those in no room yet (T-1022). */
  shuffleBreakouts: (id: string, unassignedOnly: boolean) => request<BreakoutState>("POST", `/api/v1/meetings/${id}/breakouts/shuffle`, { unassignedOnly }),
  /** Rooms and who goes where from a CSV file's text (T-1022). */
  importBreakouts: (id: string, csv: string) =>
    request<{ state: BreakoutState; placed: number; notInMeeting: string[] }>("POST", `/api/v1/meetings/${id}/breakouts/import`, { csv }),
  openBreakouts: (id: string, minutes: number | null) => request<BreakoutState>("POST", `/api/v1/meetings/${id}/breakouts/open`, { minutes }),
  closeBreakouts: (id: string) => request<BreakoutState>("POST", `/api/v1/meetings/${id}/breakouts/close`),
  setBreakoutManagers: (id: string, userIds: string[]) => request<BreakoutState>("PUT", `/api/v1/meetings/${id}/breakouts/managers`, { userIds }),
  takeBreakoutControl: (id: string) => request<BreakoutState>("POST", `/api/v1/meetings/${id}/breakouts/control`),
  setBreakoutAutoMove: (id: string, autoMove: boolean) => request<BreakoutState>("PUT", `/api/v1/meetings/${id}/breakouts/settings`, { autoMove }),
  /** One more room, closed until opened; deleting needs the room closed (T-712). */
  addBreakout: (id: string) => request<BreakoutState>("POST", `/api/v1/meetings/${id}/breakouts/rooms`),
  deleteBreakout: (id: string, roomId: string) => request<BreakoutState>("DELETE", `/api/v1/meetings/${id}/breakouts/rooms/${roomId}`),
  renameBreakout: (id: string, roomId: string, name: string) =>
    request<BreakoutState>("PUT", `/api/v1/meetings/${id}/breakouts/rooms/${roomId}/name`, { name }),
  announceToBreakouts: (id: string, text: string) => request<BreakoutState>("POST", `/api/v1/meetings/${id}/breakouts/announce`, { text }),
  /** The organiser's: each time the meeting met. */
  rooms: (id: string) => request<MeetingRoom[]>("GET", `/api/v1/meetings/${id}/rooms`),
  attendance: (callId: string) => request<AttendanceReport>("GET", `/api/v1/calls/${callId}/attendance`),
  /** The report as a CSV file (the server names it). */
  attendanceCsv: async (callId: string): Promise<{ blob: Blob; name: string }> => {
    const response = await fetch(`${config().apiUrl}/api/v1/calls/${callId}/attendance.csv`, { headers: { Accept: "text/csv", ...sessionHeaders() } });
    if (!response.ok) throw new ApiError(response.status, `http_${response.status}`, response.statusText);
    const name = /filename="?([^";]+)"?/.exec(response.headers.get("Content-Disposition") ?? "")?.[1] ?? "attendance.csv";
    return { blob: await response.blob(), name };
  },
  /** The Q&A as a CSV file (T-172), for organizers and co-organizers. */
  questionsCsv: async (id: string): Promise<Blob> => {
    const response = await fetch(`${config().apiUrl}/api/v1/meetings/${id}/questions/export`, { headers: { Accept: "text/csv", ...sessionHeaders() } });
    if (!response.ok) throw new ApiError(response.status, `http_${response.status}`, response.statusText);
    return response.blob();
  },
  byCode: (code: string) => request<MeetingLobby>("GET", `/api/v1/meetings/by-code/${encodeURIComponent(code)}`),
  /** Whether this ID and passcode let me in (T-999), without joining; a wrong ID and a wrong passcode are the same 404. */
  checkCode: (code: string, passcode: string | null) => request<boolean>("POST", `/api/v1/meetings/by-code/${encodeURIComponent(code)}/check`, { passcode }),
  /** Joins by code; the passcode or the link's secret (T-1000) only when not invited. Returns the meeting, whose chat holds its call. */
  join: (code: string, passcode: string | null, linkSecret: string | null = null) =>
    request<Meeting>("POST", `/api/v1/meetings/by-code/${encodeURIComponent(code)}/join`, { passcode, linkSecret }),
  /** How to share a meeting (T-1000): what I may know of it. */
  joinInfo: (id: string) => request<MeetingJoinInfo>("GET", `/api/v1/meetings/${id}/join-info`),
  /** A new ID, passcode and link; the old ones stop working and everyone invited is sent the new. */
  renewJoinInfo: (id: string) => request<MeetingJoinInfo>("POST", `/api/v1/meetings/${id}/join-info/renew`),
  /** A channel meeting into my own calendar (T-548). */
  addToCalendar: (meetingId: string) => request<Meeting>("POST", `/api/v1/meetings/${meetingId}/add-to-calendar`),
  /** A channel's calendar (T-547): its meetings that overlap [from, to). */
  channel: (teamId: string, channelId: string, from: Date, to: Date) => request<Meeting[]>("GET",
    `/api/v1/teams/${teamId}/channels/${channelId}/meetings?from=${encodeURIComponent(from.toISOString())}&to=${encodeURIComponent(to.toISOString())}`),
  /** My meetings that overlap [from, to) (at most 62 days). */
  list: (from: Date, to: Date) =>
    request<Meeting[]>("GET", `/api/v1/meetings?from=${encodeURIComponent(from.toISOString())}&to=${encodeURIComponent(to.toISOString())}`),
  /** A new meeting, its passcode and the link to share. */
  create: (input: MeetingInput) => request<{ meeting: Meeting; passcode: string; link: string }>("POST", "/api/v1/meetings", input),
  /** "Send update" (T-796): my meeting's new title, times, details and invitees; the invitees still invited are told it changed. */
  update: (id: string, input: Pick<MeetingInput, "title" | "descriptionHtml" | "startAt" | "endAt" | "timeZone" | "recurrence" | "invitees" | "location" | "allDay">) =>
    request<Meeting>("PUT", `/api/v1/meetings/${id}`, input),
  options: (id: string) => request<MeetingOptions>("GET", `/api/v1/meetings/${id}/options`),
  /** "Provide CART captions" > "Copy link" (T-793): the captioner's link, null while the option is off. */
  cartLink: (id: string) => request<string | null>("GET", `/api/v1/meetings/${id}/cart-link`),
  setOptions: (id: string, options: MeetingOptions) => request<MeetingOptions>("PUT", `/api/v1/meetings/${id}/options`, options),
  cancel: (id: string) => request<Meeting>("POST", `/api/v1/meetings/${id}/cancel`),
  /** One occurrence of a recurring meeting only (T-141). */
  cancelOccurrence: (id: string, occurrence: string) =>
    request<Meeting>("POST", `/api/v1/meetings/${id}/occurrences/cancel?occurrence=${encodeURIComponent(occurrence)}`),
  /** The series from one occurrence on (T-1009), to change or cancel "this and all following"; changing them makes a series of its own. */
  following: (id: string, occurrence: string) => request<Meeting>("GET", `/api/v1/meetings/${id}/following?occurrence=${encodeURIComponent(occurrence)}`),
  changeFollowing: (id: string, occurrence: string, input: Pick<MeetingInput, "title" | "descriptionHtml" | "startAt" | "endAt" | "timeZone" | "recurrence" | "invitees" | "location" | "allDay">) =>
    request<Meeting>("PUT", `/api/v1/meetings/${id}/following?occurrence=${encodeURIComponent(occurrence)}`, input),
  cancelFollowing: (id: string, occurrence: string) => request<Meeting>("POST", `/api/v1/meetings/${id}/following/cancel?occurrence=${encodeURIComponent(occurrence)}`),
  moveOccurrence: (id: string, occurrence: string, startAt: Date, endAt: Date) =>
    request<Meeting>("PUT", `/api/v1/meetings/${id}/occurrences?occurrence=${encodeURIComponent(occurrence)}`,
      { startAt: startAt.toISOString(), endAt: endAt.toISOString() }),
  /** One occurrence's time, title, details (T-960) and place (T-1006); empty details or place are none. The invitees are people to add to it alone, the removed ones are taken off it alone (T-1013). */
  editOccurrence: (id: string, occurrence: string, change: { startAt: string; endAt: string; title: string; descriptionHtml: string; location?: string; invitees?: MeetingInput["invitees"]; removed?: MeetingInput["invitees"] }) =>
    request<Meeting>("PUT", `/api/v1/meetings/${id}/occurrences?occurrence=${encodeURIComponent(occurrence)}`, change),
  /** An answer, with a note for the organiser when given ("RSVP with note", T-549). */
  respond: (id: string, response: number, note?: string, occurrenceStart?: string, proposal?: { startAt: string; endAt: string }) =>
    request<Meeting>("POST", `/api/v1/meetings/${id}/response`,
      { response, ...(note ? { note } : {}), ...(occurrenceStart ? { occurrenceStart } : {}), ...(proposal ? { proposal } : {}) }),
  /** Moves my meeting to the time an invitee proposed (T-1007), as I saw it. */
  acceptProposal: (id: string, who: { userId: string } | { email: string }, startAt: string) => request<Meeting>("POST", `/api/v1/meetings/${id}/proposal/accept`, { ...who, startAt }),
  /** Forwards a meeting I was invited to (T-458): the people come as optional invitees. */
  /** occurrenceStart: just that occurrence of a recurring meeting (T-747); otherwise the whole series. */
  forward: (id: string, userIds: string[], note: string | null, occurrenceStart?: string | null) =>
    request<Meeting>("POST", `/api/v1/meetings/${id}/forward`, { userIds, note, occurrenceStart: occurrenceStart ?? null }),
  /** Takes a cancelled meeting off my own calendar (T-456). */
  removeFromCalendar: (id: string) => request<boolean>("POST", `/api/v1/meetings/${id}/remove-from-calendar`),
};

/** The meeting as far as a recap shows it (T-881), for someone the recap was shared with who cannot see the meeting itself. */
export function recapMeeting(recap: MeetingRecap): Meeting {
  return { id: recap.meetingId, title: recap.title, conversationId: recap.conversationId } as Meeting;
}

/** Someone who asked for a recap (T-882). */
export interface RecapAccessRequest { userId: string; displayName: string; requestedAt: string }
