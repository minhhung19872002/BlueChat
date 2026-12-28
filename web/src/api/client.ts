import { insufficientClaims, sessionHeaders, signIn } from "../auth/auth";
import { config } from "../config";
import i18n from "../i18n";
import type { MessagePlace, ChannelDetails, ChannelPins, FeedbackBody } from "./types";
import type { ChannelAutoAdd, DiscoverPost, ChatJoinLink, ChatJoinPreview, TeamAnalytics, TeamAnalyticsRow, ChatMessage, ChatSection, SharedFile, SharedLink, PersonProfile, Conversation, ConversationMember, LinkPreview, Me, Person, MessageChanges, MessagePage, Draft, PinnedMessage, ReadReceipts, SavedMessage, MessageReminder, FollowedPost, ScheduledMessage, UserSettings, Team, TeamChannel, TeamMember, TeamSettings, PublicTeam, DeletedChannel, ChannelPost, TeamJoinRequest, PrivateChannelMember, PrivateChannelSummary, ChannelModeration, TeamTag, ChannelNote, ChannelShare, ChannelInvite, TeamTemplate, TeamCodeJoin, TeamLink, ChannelFolder, ChannelMentions, ActivityEntry, FileHit, FileVersion } from "./types";
import { DRAFT_DEVICE } from "./draftRevision";
import { send } from "./leaving";

// All HTTP calls go through this module (spec §13): it adds the session's CSRF header and the UI language, unwraps the
// { success, data } envelope and turns RFC 7807 problems into ApiError with a stable code.

import { ApiError, type ApiFieldError } from "./errors";
import { recordApiFailure } from "../diagnostics";
import { fromLocalInput, readerTime } from "../format";

export { ApiError, type ApiFieldError };

interface Envelope<T> {
  success: boolean;
  data: T;
}

interface Problem {
  code?: string;
  title?: string;
  errors?: ApiFieldError[];
}

/** Called when the API says the session is no longer valid (401): the app shows the sign-in page. */
let onUnauthenticated: () => void = () => undefined;
export function setUnauthenticatedHandler(handler: () => void): void {
  onUnauthenticated = handler;
}

export async function request<T>(method: string, path: string, body?: unknown, extra?: Record<string, string>): Promise<T> {
  const headers: Record<string, string> = { Accept: "application/json", "Accept-Language": i18n.language || "en" };
  Object.assign(headers, sessionHeaders(), extra);
  if (body !== undefined) headers["Content-Type"] = "application/json";

  const res = await send(config().apiUrl + path, {
    method,
    headers,
    body: body === undefined ? undefined : JSON.stringify(body),
  });

  if (res.status === 401) {
    // BlueID revoked the session's tokens (contract 7.6): sign in again at once with the claims the API asked for.
    const claims = insufficientClaims(res.headers.get("WWW-Authenticate"));
    if (claims) void signIn(i18n.language, claims);
    else onUnauthenticated();
    throw new ApiError(401, "unauthenticated", "");
  }

  const text = await res.text();
  const json: unknown = text ? JSON.parse(text) : null;
  if (!res.ok) {
    const p = (json ?? {}) as Problem;
    recordApiFailure(method, path, res.status, p.code ?? `http_${res.status}`);
    throw new ApiError(res.status, p.code ?? `http_${res.status}`, p.title ?? res.statusText, p.errors ?? []);
  }
  return (json as Envelope<T>).data;
}

export const api = {
  me: () => request<Me>("GET", "/api/v1/me"),
  settings: () => request<UserSettings>("GET", "/api/v1/me/settings"),
  notifyingApps: () => request<{ botId: string; name: string; muted: boolean }[]>("GET", "/api/v1/me/notifying-apps"),
  saveSettings: (s: UserSettings) => request<UserSettings>("PUT", "/api/v1/me/settings", s),
  /** The people I take calls for as their delegate (T-530). */
  delegators: () => request<{ userId: string; displayName: string }[]>("GET", "/api/v1/me/delegators"),
  /** Whose call groups I am in (T-767). */
  callGroupMemberships: () => request<{ userId: string; displayName: string }[]>("GET", "/api/v1/me/call-group-memberships"),
  /** A delegator's call and delegate settings, when they let me manage them (T-540). */
  delegatorCallSettings: (delegatorId: string) => request<UserSettings>("GET", `/api/v1/me/delegators/${delegatorId}/call-settings`),
  saveDelegatorCallSettings: (delegatorId: string, settings: UserSettings) =>
    request<UserSettings>("PUT", `/api/v1/me/delegators/${delegatorId}/call-settings`, settings),
  /** Feedback for the organisation's administrators (P-CHAT-14); kind 0 praise, 1 problem, 2 suggestion. */
  sendFeedback: (body: FeedbackBody) => request<{ id: string }>("POST", "/api/v1/me/feedback", body),
  conversations: () => request<Conversation[]>("GET", "/api/v1/chats"),
  /** Also the hidden chats, to find and unhide them. */
  allConversations: () => request<Conversation[]>("GET", "/api/v1/chats?includeHidden=true"),
  selfConversation: () => request<Conversation>("POST", "/api/v1/chats/self"),
  messages: (conversationId: string, page: { before?: number; after?: number; limit?: number } = {}) => {
    const query = new URLSearchParams();
    if (page.before !== undefined) query.set("beforeSequence", String(page.before));
    if (page.after !== undefined) query.set("afterSequence", String(page.after));
    if (page.limit !== undefined) query.set("limit", String(page.limit));
    return request<MessagePage>("GET", `/api/v1/chats/${conversationId}/messages?${query}`);
  },
  search: (conversationId: string, q: string, hasAttachment = false, filters: { senderId?: string; from?: string; to?: string; fileType?: string } = {}) => {
    const extra = new URLSearchParams();
    if (hasAttachment) extra.set("hasAttachment", "true");
    if (filters.senderId) extra.set("senderId", filters.senderId);
    if (filters.fileType) extra.set("fileType", filters.fileType);
    // Days in the person's own time: from the start of "from" up to the end of "to".
    if (filters.from) extra.set("from", fromLocalInput(`${filters.from}T00:00`).toISOString());
    if (filters.to) extra.set("to", readerTime(fromLocalInput(`${filters.to}T12:00`), 1, 0).toISOString());
    const rest = extra.toString();
    return request<ChatMessage[]>("GET", `/api/v1/chats/${conversationId}/search?q=${encodeURIComponent(q)}${rest ? `&${rest}` : ""}`);
  },
  scheduled: (conversationId: string) => request<ScheduledMessage[]>("GET", `/api/v1/chats/${conversationId}/scheduled`),
  schedule: (conversationId: string, text: string, sendAt: string, importance: number, replyToMessageId: string | null, html = "") =>
    request<ScheduledMessage>("POST", `/api/v1/chats/${conversationId}/scheduled`, { text, sendAt, importance, replyToMessageId, html: html || null }),
  updateScheduled: (id: string, text: string, sendAt: string, html: string | null) =>
    request<ScheduledMessage>("PUT", `/api/v1/chats/scheduled/${id}`, { text, sendAt, html }),
  cancelScheduled: (id: string) => request<{ cancelled: boolean }>("DELETE", `/api/v1/chats/scheduled/${id}`),
  drafts: () => request<Draft[]>("GET", "/api/v1/chats/drafts"),
  /** Links shared in a chat or a channel (T-345). */
  chatLinks: (conversationId: string) => request<SharedLink[]>("GET", `/api/v1/chats/${conversationId}/links`),
  channelLinks: (teamId: string, channelId: string) => request<SharedLink[]>("GET", `/api/v1/teams/${teamId}/channels/${channelId}/links`),
  chatFiles: (conversationId: string, imagesOnly: boolean) =>
    request<SharedFile[]>("GET", `/api/v1/chats/${conversationId}/files?imagesOnly=${imagesOnly}`),
  sections: () => request<ChatSection[]>("GET", "/api/v1/chats/sections"),
  createSection: (name: string) => request<ChatSection>("POST", "/api/v1/chats/sections", { name }),
  renameSection: (id: string, name: string) => request<ChatSection>("PUT", `/api/v1/chats/sections/${id}`, { name }),
  deleteSection: (id: string) => request<{ deleted: boolean }>("DELETE", `/api/v1/chats/sections/${id}`),
  unhideConversation: (conversationId: string) => request<Conversation>("DELETE", `/api/v1/chats/${conversationId}/hidden`),
  reorderPins: (conversationIds: string[]) => request<Conversation[]>("PUT", "/api/v1/chats/pins", { conversationIds }),
  reorderSections: (sectionIds: string[]) => request<ChatSection[]>("PUT", "/api/v1/chats/sections/order", { sectionIds }),
  reorderSectionChats: (sectionId: string, conversationIds: string[]) =>
    request<ChatSection>("PUT", `/api/v1/chats/sections/${sectionId}/chats`, { conversationIds }),
  moveToSection: (conversationId: string, sectionId: string | null) =>
    request<ChatSection[]>("PUT", `/api/v1/chats/${conversationId}/section`, { sectionId }),
  moveChannelToSection: (teamId: string, channelId: string, sectionId: string | null) =>
    request<ChatSection[]>("PUT", `/api/v1/teams/${teamId}/channels/${channelId}/section`, { sectionId }),
  /** One person for their profile card (T-344). */
  person: (userId: string) => request<PersonProfile>("GET", `/api/v1/people/${userId}`),
  people: (q: string) => request<Person[]>("GET", `/api/v1/people?q=${encodeURIComponent(q)}`),
  /** Who of these people has a photo, and its version (T-968). */
  personPhotos: (userIds: string[]) => request<{ userId: string; version: string }[]>("POST", "/api/v1/people/photos", { userIds }),
  /** Directory groups with their people, for "Chat with groups" (T-635). */
  chatGroups: (q: string) => request<{ id: string; displayName: string; mail: string | null; people: Person[] }[]>("GET", `/api/v1/people/groups?q=${encodeURIComponent(q)}`),
  teams: () => request<Team[]>("GET", "/api/v1/teams"),
  createTeam: (body: { name: string; description: string | null; visibility: number; firstChannelName: string; memberIds: string[]; templateId?: string | null; labelId?: string | null }) =>
    request<Team>("POST", "/api/v1/teams", body),
  setTeamImage: (teamId: string, fileId: string | null, avatar: number | null = null) => request<Team>("PUT", `/api/v1/teams/${teamId}/image`, { fileId, avatar }),
  copyTeam: (teamId: string, body: { name: string; description: string | null; visibility: number | null; copyChannels: boolean; copySettings: boolean; copyMembers: boolean; labelId?: string }) =>
    request<Team>("POST", `/api/v1/teams/${teamId}/copy`, body),
  updateTeam: (teamId: string, name: string, description: string | null, visibility?: number, labelId?: string) =>
    request<Team>("PUT", `/api/v1/teams/${teamId}`, { name, description, visibility, labelId }),
  updateTeamSettings: (teamId: string, settings: TeamSettings) => request<Team>("PUT", `/api/v1/teams/${teamId}/settings`, settings),
  publicTeams: (q: string) => request<PublicTeam[]>("GET", `/api/v1/teams/public?q=${encodeURIComponent(q)}`),
  archiveTeam: (teamId: string, archived: boolean) => request<Team>("POST", `/api/v1/teams/${teamId}/${archived ? "archive" : "unarchive"}`),
  deleteTeam: (teamId: string) => request<unknown>("DELETE", `/api/v1/teams/${teamId}`),
  setTeamCode: (teamId: string, generate: boolean) => request<Team>(generate ? "POST" : "DELETE", `/api/v1/teams/${teamId}/code`),
  joinTeamWithCode: (code: string) => request<TeamCodeJoin>("POST", "/api/v1/teams/join-with-code", { code }),
  teamLink: (teamId: string) => request<TeamLink>("GET", `/api/v1/teams/${teamId}/link`),
  joinTeamWithLink: (teamId: string) => request<TeamCodeJoin>("POST", `/api/v1/teams/${teamId}/link/join`),
  teamRequests: (teamId: string) => request<TeamJoinRequest[]>("GET", `/api/v1/teams/${teamId}/requests`),
  requestTeamMembers: (teamId: string, userIds: string[]) => request<TeamJoinRequest[]>("POST", `/api/v1/teams/${teamId}/requests`, { userIds }),
  answerTeamRequest: (teamId: string, userId: string, accept: boolean) =>
    request<TeamJoinRequest[]>("POST", `/api/v1/teams/${teamId}/requests/${userId}/${accept ? "accept" : "deny"}`),
  setChannelPreference: (teamId: string, channelId: string, change: { hidden?: boolean; pinned?: boolean }) =>
    request<TeamChannel>("PUT", `/api/v1/teams/${teamId}/channels/${channelId}/preference`, change),
  reorderTeams: (ids: string[]) => request<unknown>("PUT", "/api/v1/teams/order", { ids }),
  reorderPinnedChannels: (ids: string[]) => request<unknown>("PUT", "/api/v1/teams/pinned-channels/order", { ids }),
  joinTeam: (teamId: string) => request<Team>("POST", `/api/v1/teams/${teamId}/join`),
  leaveTeam: (teamId: string) => request<unknown>("POST", `/api/v1/teams/${teamId}/leave`),
  teamMembers: (teamId: string) => request<TeamMember[]>("GET", `/api/v1/teams/${teamId}/members`),
  /** Analytics across my teams, and for one team (T-593): the last 7, 30 or 90 days. */
  teamsAnalytics: (days: number) => request<TeamAnalyticsRow[]>("GET", `/api/v1/teams/analytics?days=${days}`),
  teamAnalytics: (teamId: string, days: number) => request<TeamAnalytics>("GET", `/api/v1/teams/${teamId}/analytics?days=${days}`),
  addTeamMembers: (teamId: string, userIds: string[], role: number) => request<TeamMember[]>("POST", `/api/v1/teams/${teamId}/members`, { userIds, role }),
  inviteTeamGuest: (teamId: string, email: string, displayName: string | null) => request<TeamMember[]>("POST", `/api/v1/teams/${teamId}/guests`, { email, displayName }),
  setTeamRole: (teamId: string, userId: string, role: number) => request<TeamMember[]>("PUT", `/api/v1/teams/${teamId}/members/${userId}`, { role }),
  removeTeamMember: (teamId: string, userId: string) => request<unknown>("DELETE", `/api/v1/teams/${teamId}/members/${userId}`),
  createChannel: (teamId: string, name: string, description: string | null, type = 0, memberIds: string[] = []) =>
    request<TeamChannel>("POST", `/api/v1/teams/${teamId}/channels`, { name, description, type, memberIds }),
  channelModeration: (teamId: string, channelId: string) => request<ChannelModeration>("GET", `/api/v1/teams/${teamId}/channels/${channelId}/moderation`),
  /** "Renew now" (T-741). */
  renewTeam: (teamId: string) => request<Team>("POST", `/api/v1/teams/${teamId}/renew`),
  /** Team owners recommend a standard channel (T-740). */
  setChannelRecommended: (teamId: string, channelId: string, recommended: boolean) =>
    request<unknown>("PUT", `/api/v1/teams/${teamId}/channels/${channelId}/recommended`, { recommended }),
  /** Archives or restores a channel (T-738). */
  setChannelArchived: (teamId: string, channelId: string, archived: boolean) =>
    request<unknown>("PUT", `/api/v1/teams/${teamId}/channels/${channelId}/archived`, { archived }),
  /** The channel details pane (T-737). */
  channelDetails: (teamId: string, channelId: string) => request<ChannelDetails>("GET", `/api/v1/teams/${teamId}/channels/${channelId}/details`),
  /** The channel's pinned posts (T-736). */
  channelPins: (teamId: string, channelId: string) => request<ChannelPins>("GET", `/api/v1/teams/${teamId}/channels/${channelId}/pinned`),
  setPostPinned: (teamId: string, channelId: string, postId: string, pinned: boolean) =>
    request<ChannelPins>("PUT", `/api/v1/teams/${teamId}/channels/${channelId}/posts/${postId}/pinned`, { pinned }),
  setChannelModeration: (teamId: string, channelId: string, moderation: Omit<ChannelModeration, "youModerate">) =>
    request<ChannelModeration>("PUT", `/api/v1/teams/${teamId}/channels/${channelId}/moderation`, moderation),
  teamTags: (teamId: string) => request<TeamTag[]>("GET", `/api/v1/teams/${teamId}/tags`),
  createTeamTag: (teamId: string, name: string, userIds: string[], description: string | null = null) => request<TeamTag>("POST", `/api/v1/teams/${teamId}/tags`, { name, userIds, description }),
  updateTeamTag: (teamId: string, tagId: string, name: string, userIds: string[], description: string | null = null) => request<TeamTag>("PUT", `/api/v1/teams/${teamId}/tags/${tagId}`, { name, userIds, description }),
  deleteTeamTag: (teamId: string, tagId: string) => request<unknown>("DELETE", `/api/v1/teams/${teamId}/tags/${tagId}`),
  channelNote: (teamId: string, channelId: string) => request<ChannelNote>("GET", `/api/v1/teams/${teamId}/channels/${channelId}/note`),
  saveChannelNote: (teamId: string, channelId: string, html: string, baseVersion: number) =>
    request<ChannelNote>("PUT", `/api/v1/teams/${teamId}/channels/${channelId}/note`, { html, baseVersion }),
  channelShares: (teamId: string, channelId: string) => request<ChannelShare[]>("GET", `/api/v1/teams/${teamId}/channels/${channelId}/shares`),
  shareChannel: (teamId: string, channelId: string, targetTeamId: string) =>
    request<ChannelShare[]>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/shares/${targetTeamId}`),
  approveChannelShare: (teamId: string, channelId: string, targetTeamId: string, approve: boolean) =>
    request<ChannelShare[]>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/shares/${targetTeamId}/${approve ? "approve" : "reject"}`),
  channelShareTargets: (teamId: string, channelId: string, ownerId: string) =>
    request<{ teamId: string; teamName: string }[]>("GET", `/api/v1/teams/${teamId}/channels/${channelId}/share-targets?ownerId=${encodeURIComponent(ownerId)}`),
  pushConfig: () => request<{ enabled: boolean; publicKey: string | null }>("GET", "/api/v1/push/config"),
  pushSubscribe: (endpoint: string, p256dh: string, auth: string) => request<unknown>("POST", "/api/v1/push/subscriptions", { endpoint, p256dh, auth }),
  pushUnsubscribe: (endpoint: string) => request<unknown>("POST", "/api/v1/push/subscriptions/remove", { endpoint }),
  setChannelNotifications: (teamId: string, channelId: string, notifications: { notifyNewPosts?: boolean; notifyBanner?: boolean; includeThreadReplies?: boolean; muted?: boolean; notifyTagMentions?: boolean; followNewPosts?: boolean }) =>
    request<TeamChannel>("PUT", `/api/v1/teams/${teamId}/channels/${channelId}/preference`, notifications),
  followPost: (teamId: string, channelId: string, postId: string, following: boolean) =>
    request<unknown>(following ? "PUT" : "DELETE", `/api/v1/teams/${teamId}/channels/${channelId}/posts/${postId}/follow`),
  renameFile: (fileId: string, name: string, dlpOverrideReason?: string) => request<unknown>("PUT", `/api/v1/files/${fileId}/name`, { name, dlpOverrideReason }),
  /** An image's alt text (T-707), by its uploader; empty removes it. */
  setFileAltText: (fileId: string, altText: string) => request<unknown>("PUT", `/api/v1/files/${fileId}/alt-text`, { altText }),
  deleteFile: (fileId: string) => request<unknown>("DELETE", `/api/v1/files/${fileId}`),
  fileVersions: (fileId: string) => request<FileVersion[]>("GET", `/api/v1/files/${fileId}/versions`),
  addFileVersion: (fileId: string, uploadId: string, dlpOverrideReason?: string) =>
    request<unknown>("POST", `/api/v1/files/${fileId}/versions`, { fileId: uploadId, dlpOverrideReason }),
  restoreFileVersion: (fileId: string, versionId: string, dlpOverrideReason?: string) =>
    request<unknown>("POST", `/api/v1/files/${fileId}/versions/${versionId}/restore`, { dlpOverrideReason }),
  /** I opened a file (T-708). */
  markFileOpened: (fileId: string) => request<unknown>("POST", `/api/v1/files/${fileId}/opened`),
  filesOverview: (view: "recent" | "sharedByMe" | "sharedWithMe" | "inTeams" | "recentlyOpened" | "favorites") => request<FileHit[]>("GET", `/api/v1/files/overview?view=${view}`),
  /** Marks a file as one of my favorites, or takes the mark off (T-735). */
  setFileFavorite: (fileId: string, favorite: boolean) => request<void>("PUT", `/api/v1/files/${fileId}/favorite`, { favorite }),
  /** A group chat's shared notes (T-1023); a save names the version it started from. */
  chatNotes: (conversationId: string) => request<ChannelNote>("GET", `/api/v1/chats/${conversationId}/notes`),
  saveChatNotes: (conversationId: string, html: string, baseVersion: number) =>
    request<ChannelNote>("PUT", `/api/v1/chats/${conversationId}/notes`, { html, baseVersion }),
  chatNotePeople: (conversationId: string) => request<{ userId: string; displayName: string }[]>("GET", `/api/v1/chats/${conversationId}/notes/people`),
  checkChatNoteItem: (conversationId: string, itemId: string, checked: boolean) =>
    request<ChannelNote>("PUT", `/api/v1/chats/${conversationId}/notes/items/${itemId}`, { checked }),
  chatTabs: (conversationId: string) => request<{ id: string; name: string; url: string; app?: import("./apps").AppTabInfo | null }[]>("GET", `/api/v1/chats/${conversationId}/tabs`),
  addChatTab: (conversationId: string, name: string, url: string, appId?: string) =>
    request<unknown>("POST", `/api/v1/chats/${conversationId}/tabs`, appId ? { name, url, appId } : { name, url }),
  renameChatTab: (conversationId: string, tabId: string, name: string) => request<unknown>("PUT", `/api/v1/chats/${conversationId}/tabs/${tabId}`, { name }),
  removeChatTab: (conversationId: string, tabId: string) => request<unknown>("DELETE", `/api/v1/chats/${conversationId}/tabs/${tabId}`),
  channelTabs: (teamId: string, channelId: string) => request<{ id: string; name: string; url: string; app?: import("./apps").AppTabInfo | null }[]>(
    "GET", `/api/v1/teams/${teamId}/channels/${channelId}/tabs`),
  /** A website tab (url) or a tab of one of the organisation's apps (appId; D87). */
  addChannelTab: (teamId: string, channelId: string, name: string, url: string, appId?: string) =>
    request<unknown>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/tabs`, { name, url, appId }),
  renameChannelTab: (teamId: string, channelId: string, tabId: string, name: string) =>
    request<unknown>("PUT", `/api/v1/teams/${teamId}/channels/${channelId}/tabs/${tabId}`, { name }),
  removeChannelTab: (teamId: string, channelId: string, tabId: string) => request<unknown>("DELETE", `/api/v1/teams/${teamId}/channels/${channelId}/tabs/${tabId}`),
  activity: () => request<ActivityEntry[]>("GET", "/api/v1/activity?limit=100"),
  activitySeen: () => request<unknown>("POST", "/api/v1/activity/seen"),
  activityRead: (id: string, read: boolean) => request<unknown>("POST", `/api/v1/activity/${id}/${read ? "read" : "unread"}`),
  activityReadAll: () => request<unknown>("POST", "/api/v1/activity/read-all"),
  teamTemplates: () => request<TeamTemplate[]>("GET", "/api/v1/teams/templates"),
  /** Every template, hidden ones too (T-051): for template keepers and policy admins. */
  allTeamTemplates: () => request<TeamTemplate[]>("GET", "/api/v1/teams/templates?all=true"),
  channelInvites: (teamId: string) => request<ChannelInvite[]>("GET", `/api/v1/teams/${teamId}/channel-invites`),
  answerChannelInvite: (teamId: string, channelId: string, accept: boolean) =>
    request<unknown>("POST", `/api/v1/teams/${teamId}/channel-invites/${channelId}/${accept ? "accept" : "decline"}`),
  unshareChannel: (teamId: string, channelId: string, targetTeamId: string) =>
    request<unknown>("DELETE", `/api/v1/teams/${teamId}/channels/${channelId}/shares/${targetTeamId}`),
  privateChannels: (teamId: string) => request<PrivateChannelSummary[]>("GET", `/api/v1/teams/${teamId}/private-channels`),
  channelAutoAdd: (teamId: string, channelId: string) => request<ChannelAutoAdd>("GET", `/api/v1/teams/${teamId}/channels/${channelId}/auto-add`),
  setChannelAutoAdd: (teamId: string, channelId: string, rule: ChannelAutoAdd) =>
    request<ChannelAutoAdd>("PUT", `/api/v1/teams/${teamId}/channels/${channelId}/auto-add`, rule),
  channelMembers: (teamId: string, channelId: string) => request<PrivateChannelMember[]>("GET", `/api/v1/teams/${teamId}/channels/${channelId}/members`),
  addChannelMembers: (teamId: string, channelId: string, userIds: string[]) =>
    request<PrivateChannelMember[]>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/members`, { userIds }),
  setChannelRole: (teamId: string, channelId: string, userId: string, role: number) =>
    request<PrivateChannelMember[]>("PUT", `/api/v1/teams/${teamId}/channels/${channelId}/members/${userId}`, { role }),
  removeChannelMember: (teamId: string, channelId: string, userId: string) =>
    request<unknown>("DELETE", `/api/v1/teams/${teamId}/channels/${channelId}/members/${userId}`),
  updateChannel: (teamId: string, channelId: string, name: string, description: string | null, layout: number | null = null) =>
    request<TeamChannel>("PUT", `/api/v1/teams/${teamId}/channels/${channelId}`, { name, description, layout }),
  deleteChannel: (teamId: string, channelId: string) => request<unknown>("DELETE", `/api/v1/teams/${teamId}/channels/${channelId}`),
  deletedChannels: (teamId: string) => request<DeletedChannel[]>("GET", `/api/v1/teams/${teamId}/channels/deleted`),
  restoreChannel: (teamId: string, channelId: string) => request<TeamChannel>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/restore`),
  /** Meet now in a channel (T-146): a post announces it and the room opens. */
  meetNow: (teamId: string, channelId: string, title: string | null) =>
    request<{ postId: string; meetingId: string; title: string }>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/meet-now`, { title, video: true }),
  /** Meet now from a post's replies (T-1030): the room opens in that post, or the one on now is joined. */
  meetInPost: (teamId: string, channelId: string, postId: string) =>
    request<{ postId: string; meetingId: string; title: string }>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/posts/${postId}/meet-now`),
  /** Join a channel meeting from its post (joins the post's thread first). */
  joinChannelMeeting: (teamId: string, channelId: string, postId: string) =>
    request<{ postId: string; meetingId: string; title: string }>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/posts/${postId}/join-meeting`),
  /** Most recently active first, 50 at a time: from the newest, or below the given post. */
  channelPosts: (teamId: string, channelId: string, below?: Pick<ChannelPost, "lastActivityAt" | "postId">) =>
    request<ChannelPost[]>("GET", `/api/v1/teams/${teamId}/channels/${channelId}/posts?limit=50${below ? `&before=${encodeURIComponent(below.lastActivityAt)}&beforeId=${below.postId}` : ""}`),
  channelPost: (teamId: string, channelId: string, postId: string) => request<ChannelPost>("GET", `/api/v1/teams/${teamId}/channels/${channelId}/posts/${postId}`),
  createPost: (teamId: string, channelId: string, clientMessageId: string, subject: string | null, text: string, announcementColor: string | null = null,
    attachmentIds: string[] = [], html: string | null = null, dlpOverrideReason?: string, forward?: { conversationId: string; messageId: string }[],
    announcementImageId: string | null = null, options: { repliesLimited?: boolean; importance?: number } = {}) =>
    request<ChannelPost>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/posts`,
      { clientMessageId, subject, text, announcementColor, attachmentIds, html, dlpOverrideReason, forward, announcementImageId, ...options }),
  channelMentions: (teamId: string, channelId: string) => request<ChannelMentions>("GET", `/api/v1/teams/${teamId}/channels/${channelId}/mentions`),
  channelFiles: (teamId: string, channelId: string, folderId: string | null = null) =>
    request<SharedFile[]>("GET", `/api/v1/teams/${teamId}/channels/${channelId}/files${folderId ? `?folderId=${folderId}` : ""}`),
  addChannelFile: (teamId: string, channelId: string, fileId: string, folderId: string | null = null, dlpOverrideReason?: string) =>
    request<SharedFile>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/files`, { fileId, folderId, dlpOverrideReason }),
  channelFolders: (teamId: string, channelId: string) => request<ChannelFolder[]>("GET", `/api/v1/teams/${teamId}/channels/${channelId}/folders`),
  createChannelFolder: (teamId: string, channelId: string, name: string, parentId: string | null) =>
    request<ChannelFolder>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/folders`, { name, parentId }),
  renameChannelFolder: (teamId: string, channelId: string, folderId: string, name: string) =>
    request<ChannelFolder>("PUT", `/api/v1/teams/${teamId}/channels/${channelId}/folders/${folderId}`, { name }),
  moveChannelFile: (teamId: string, channelId: string, fileId: string, folderId: string | null) =>
    request<unknown>("PUT", `/api/v1/teams/${teamId}/channels/${channelId}/files/${fileId}/folder`, { folderId }),
  deleteChannelFolder: (teamId: string, channelId: string, folderId: string) =>
    request<unknown>("DELETE", `/api/v1/teams/${teamId}/channels/${channelId}/folders/${folderId}`),
  editPostMessage: (teamId: string, channelId: string, postId: string, messageId: string, text: string, html: string | null = null, dlpOverrideReason?: string,
    importance?: number) =>
    request<ChatMessage>("PUT", `/api/v1/teams/${teamId}/channels/${channelId}/posts/${postId}/messages/${messageId}`, { text, html, dlpOverrideReason, importance }),
  setPostMessageDeleted: (teamId: string, channelId: string, postId: string, messageId: string, deleted: boolean) => deleted
    ? request<ChatMessage>("DELETE", `/api/v1/teams/${teamId}/channels/${channelId}/posts/${postId}/messages/${messageId}`)
    : request<ChatMessage>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/posts/${postId}/messages/${messageId}/restore`),
  reactToPostMessage: (teamId: string, channelId: string, postId: string, messageId: string, emoji: string, present: boolean) =>
    request<ChatMessage>("PUT", `/api/v1/teams/${teamId}/channels/${channelId}/posts/${postId}/messages/${messageId}/reactions`, { emoji, present }),
  /** The channels one's own post is in, and setting them (T-080). */
  postChannels: (teamId: string, channelId: string, postId: string) =>
    request<{ teamId: string; channelId: string }[]>("GET", `/api/v1/teams/${teamId}/channels/${channelId}/posts/${postId}/channels`),
  setPostChannels: (teamId: string, channelId: string, postId: string, channels: { teamId: string; channelId: string }[]) =>
    request<{ teamId: string; channelId: string }[]>("PUT", `/api/v1/teams/${teamId}/channels/${channelId}/posts/${postId}/channels`, { channels }),
  crossPost: (clientMessageId: string, channels: { teamId: string; channelId: string }[], subject: string | null, text: string, html: string | null = null,
    options: { repliesLimited?: boolean; importance?: number; announcementColor?: string; announcementImageId?: string | null } = {}) =>
    request<ChannelPost[]>("POST", "/api/v1/teams/cross-post", { clientMessageId, channels, subject, text, html, ...options }),
  replyToPost: (teamId: string, channelId: string, postId: string, clientMessageId: string, text: string, html: string | null = null, dlpOverrideReason?: string,
    alsoToChannel = false, attachmentIds: string[] = []) =>
    request<ChatMessage>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/posts/${postId}/replies`,
      { clientMessageId, text, html, dlpOverrideReason, alsoToChannel, ...(attachmentIds.length ? { attachmentIds } : {}) }),
  directConversation: (userId: string) => request<Conversation>("POST", "/api/v1/chats/direct", { userId }),
  /** A chat with a member of another organisation, by e-mail address (external access, D88). */
  externalConversation: (address: string) => request<Conversation>("POST", "/api/v1/chats/external", { address }),
  /** An Action.Execute or Action.Submit on a bot's card (T-212), in a chat or a channel post's conversation. */
  cardAction: (conversationId: string, messageId: string, action: { type: string; verb?: string; data?: unknown; inputs: Record<string, string> }) =>
    request<boolean>("POST", `/api/v1/chats/${conversationId}/messages/${messageId}/card-actions`, action),
  /** People of other organisations I blocked (T-742: "Settings > Privacy > Edit blocked contacts"). */
  blockedContacts: () => request<{ conversationId: string; displayName: string; email: string | null; group: boolean }[]>("GET", "/api/v1/me/blocked-contacts"),
  /** Accepts (or unblocks) a chat someone of another organisation started, or blocks them (T-239). */
  answerExternal: (conversationId: string, blocked: boolean) =>
    request<Conversation>("PUT", `/api/v1/chats/${conversationId}/external-request`, { blocked }),
  groupConversation: (title: string, participantIds: string[]) => request<Conversation>("POST", "/api/v1/chats/group", { title, participantIds }),
  /** history: 0 none, 1 the last `days` days, 2 all (server numbering). */
  /** A person of another organisation into a group chat by e-mail address (T-239): one other organisation per group chat. */
  addExternalMember: (conversationId: string, address: string) =>
    request<ChatMessage>("POST", `/api/v1/chats/${conversationId}/external-members`, { address }),
  addMembers: (conversationId: string, userIds: string[], history: number, historyDays: number | null) =>
    request<ChatMessage>("POST", `/api/v1/chats/${conversationId}/members`, { userIds, history, historyDays }),
  /** A group chat's join link (T-642). */
  joinLink: (conversationId: string) => request<ChatJoinLink>("GET", `/api/v1/chats/${conversationId}/join-link`),
  setJoinLink: (conversationId: string, on: boolean) => request<ChatJoinLink>("PUT", `/api/v1/chats/${conversationId}/join-link`, { on }),
  joinPreview: (token: string) => request<ChatJoinPreview>("GET", `/api/v1/chats/join/${encodeURIComponent(token)}`),
  joinByLink: (token: string) => request<{ conversationId: string }>("POST", `/api/v1/chats/join/${encodeURIComponent(token)}`),
  removeMember: (conversationId: string, userId: string) => request<ChatMessage>("DELETE", `/api/v1/chats/${conversationId}/members/${userId}`),
  leave: (conversationId: string, removeHistory = false) =>
    request<ChatMessage>("POST", `/api/v1/chats/${conversationId}/leave${removeHistory ? "?removeHistory=true" : ""}`),
  setConversationImage: (conversationId: string, fileId: string | null) =>
    request<ChatMessage>("PUT", `/api/v1/chats/${conversationId}/image`, { fileId }),
  rename: (conversationId: string, title: string) => request<ChatMessage>("PUT", `/api/v1/chats/${conversationId}/title`, { title }),
  members: (conversationId: string) => request<ConversationMember[]>("GET", `/api/v1/chats/${conversationId}/members`),
  /** Names of people who left or were removed (BUG-096). */
  formerMembers: (conversationId: string) => request<{ userId: string; displayName: string }[]>("GET", `/api/v1/chats/${conversationId}/former-members`),
  saveDraft: (conversationId: string, text: string, replyToMessageId: string | null, importance: number, html = "", revision = 0) =>
    request<Draft | null>("PUT", `/api/v1/chats/${conversationId}/draft`, { text, replyToMessageId, importance, html: html || null, revision, device: DRAFT_DEVICE }),
  /** Where a forwarded message's original stands, if I may read it there (T-980). */
  messagePlace: (conversationId: string, messageId: string) => request<MessagePlace>("GET", `/api/v1/messages/${conversationId}/${messageId}/place`),
  /** A copy of a file I may read, ready to attach in this chat (T-335). */
  copyFileToChannel: (teamId: string, channelId: string, fileId: string) =>
    request<{ id: string; name: string; size: number }>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/files/copy`, { fileId }),
  copyFileToChat: (conversationId: string, fileId: string) => request<{ id: string; name: string; size: number }>("POST", `/api/v1/chats/${conversationId}/files/copy`, { fileId }),
  sendMessage: (conversationId: string, clientMessageId: string, text: string,
    options: { replyToMessageId?: string; forward?: { conversationId: string; messageId: string }[]; importance?: number; html?: string; attachmentIds?: string[]; draftRevision?: number;
      /** Why a message a DLP policy covers is sent anyway, when the policy allows it (T-254). */
      dlpOverrideReason?: string } = {}) =>
    request<ChatMessage>("POST", `/api/v1/chats/${conversationId}/messages`, { clientMessageId, text, ...options, draftDevice: DRAFT_DEVICE }),
  readBy: (conversationId: string, messageId: string) => request<string[]>("GET", `/api/v1/chats/${conversationId}/messages/${messageId}/read-by`),
  receipts: (conversationId: string) => request<ReadReceipts>("GET", `/api/v1/chats/${conversationId}/receipts`),
  linkPreview: (conversationId: string, messageId: string) =>
    request<LinkPreview | null>("GET", `/api/v1/chats/${conversationId}/messages/${messageId}/link-preview`),
  pinnedMessage: (conversationId: string) => request<PinnedMessage | null>("GET", `/api/v1/chats/${conversationId}/pinned-message`),
  setPinnedMessage: (conversationId: string, messageId: string | null) => messageId
    ? request<PinnedMessage | null>("PUT", `/api/v1/chats/${conversationId}/pinned-message`, { messageId })
    : request<PinnedMessage | null>("DELETE", `/api/v1/chats/${conversationId}/pinned-message`),
  savedMessages: (before?: string, where: "All" | "Chats" | "Channels" = "All") =>
    request<SavedMessage[]>("GET", `/api/v1/chats/saved?where=${where}${before ? `&before=${encodeURIComponent(before)}` : ""}`),
  /** Saves or unsaves a channel message for oneself (T-027). */
  setPostMessageSaved: (teamId: string, channelId: string, postId: string, messageId: string, saved: boolean) =>
    request<{ saved: boolean }>(saved ? "PUT" : "DELETE", `/api/v1/teams/${teamId}/channels/${channelId}/posts/${postId}/messages/${messageId}/saved`),
  reminders: () => request<MessageReminder[]>("GET", "/api/v1/me/reminders"),
  followedPosts: () => request<FollowedPost[]>("GET", "/api/v1/me/followed-posts"),
  markFollowedPost: (postId: string, read: boolean) => request<unknown>("POST", `/api/v1/me/followed-posts/${postId}/${read ? "read" : "unread"}`),
  /** The Discover feed (T-840): older posts with `before`, the last one's activity time. */
  discover: (before?: string, limit = 20) => request<DiscoverPost[]>("GET",
    `/api/v1/me/discover?limit=${limit}${before ? `&before=${encodeURIComponent(before)}` : ""}`),
  setReminder: (messageId: string, dueAt: string) => request<MessageReminder>("PUT", `/api/v1/me/reminders/${messageId}`, { dueAt }),
  completeReminder: (messageId: string, completed: boolean) =>
    request<MessageReminder>(completed ? "PUT" : "DELETE", `/api/v1/me/reminders/${messageId}/completed`),
  removeReminder: (messageId: string) => request<{ removed: boolean }>("DELETE", `/api/v1/me/reminders/${messageId}`),
  setMessageSaved: (conversationId: string, messageId: string, saved: boolean) =>
    request<{ saved: boolean }>(saved ? "PUT" : "DELETE", `/api/v1/chats/${conversationId}/messages/${messageId}/saved`),
  changes: (conversationId: string, after: number) =>
    request<MessageChanges>("GET", `/api/v1/chats/${conversationId}/changes?after=${after}`),
  editMessage: (conversationId: string, messageId: string, text: string, html?: string, importance?: number, dlpOverrideReason?: string) =>
    request<ChatMessage>("PUT", `/api/v1/chats/${conversationId}/messages/${messageId}`, { text, html: html || null, importance, dlpOverrideReason }),
  deleteMessage: (conversationId: string, messageId: string) =>
    request<ChatMessage>("DELETE", `/api/v1/chats/${conversationId}/messages/${messageId}`),
  restoreMessage: (conversationId: string, messageId: string) =>
    request<ChatMessage>("POST", `/api/v1/chats/${conversationId}/messages/${messageId}/restore`),
  setReaction: (conversationId: string, messageId: string, emoji: string, present: boolean) =>
    request<ChatMessage>("POST", `/api/v1/chats/${conversationId}/messages/${messageId}/reactions${present ? "" : "/remove"}`, { emoji }),
  /** Pin, unpin, hide, mute, unmute or mark a chat as unread; the state belongs to the signed-in user only. */
  listAction: (conversationId: string, action: "pin" | "unpin" | "hide" | "mute" | "unmute" | "markUnread" | "removeHistory") => {
    const path = `/api/v1/chats/${conversationId}`;
    switch (action) {
      case "pin": return request<Conversation>("PUT", `${path}/pin`);
      case "unpin": return request<Conversation>("DELETE", `${path}/pin`);
      case "hide": return request<Conversation>("PUT", `${path}/hidden`);
      case "mute": return request<Conversation>("PUT", `${path}/mute`);
      case "unmute": return request<Conversation>("DELETE", `${path}/mute`);
      case "markUnread": return request<Conversation>("POST", `${path}/unread`);
      // For me only, a one-on-one chat (T-478).
      case "removeHistory": return request<Conversation>("DELETE", `${path}/history`);
    }
  },
  /** Marks every chat read, a batch per call (T-319). */
  markAllChatsRead: () => request<{ changed: number }>("POST", "/api/v1/chats/read-all"),
  markConversationRead: (conversationId: string, sequence: number) =>
    request<{ lastReadSequence: number }>("PUT", `/api/v1/chats/${conversationId}/read`, { sequence }),
  notifyTyping: (conversationId: string) => request<object>("POST", `/api/v1/chats/${conversationId}/typing`),
};
