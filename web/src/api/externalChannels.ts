import { request } from "./client";
import { fileObjectUrl, uploadFile } from "./tus";
import type { CallTicket } from "./calls";
import type { ActivityEntry, ChannelPost, ChatMessage, PrivateChannelMember } from "./types";

/** A shared channel of another organisation the person is in (T-073, D92); `meId` is the person there, whose messages are theirs. */
export interface ExternalChannel { hostId: string; hostName: string; teamId: string; teamName: string; channelId: string; channelName: string; meId: string;
  /** Something new from others since the last visit (T-954). */
  unread?: boolean }

/** A team of another organisation a channel is shared with; status 0 active, 1 invited (its owner answers), 2 accepted (approve it). */
export interface ExternalTeamShare { id: string; organisation: string; ownerName: string; teamName: string | null; status: number; expiresAt: string | null }

/** An invite for one of my teams, from another organisation's shared channel. */
export interface ExternalTeamInvite { shareId: string; hostId: string; hostName: string; teamId: string; teamName: string; channelId: string;
  channelName: string; invitedByName: string | null; expiresAt: string }

const base = (c: ExternalChannel) => `/api/v1/teams/${c.teamId}/channels/${c.channelId}/posts`;
// The host organisation is named in a header; there the person acts as themselves, on the channel's posts only.
const host = (c: { hostId: string }) => ({ "X-BlueChat-Host": c.hostId });

export const externalChannelsApi = {
  list: () => request<ExternalChannel[]>("GET", "/api/v1/external-channels"),
  members: (c: ExternalChannel) => request<PrivateChannelMember[]>("GET", `/api/v1/teams/${c.teamId}/channels/${c.channelId}/members`, undefined, host(c)),
  posts: (c: ExternalChannel) => request<ChannelPost[]>("GET", `${base(c)}?limit=50`, undefined, host(c)),
  post: (c: ExternalChannel, text: string, attachmentIds: string[] = []) =>
    request<ChannelPost>("POST", base(c), { clientMessageId: crypto.randomUUID(), subject: null, text, attachmentIds }, host(c)),
  reply: (c: ExternalChannel, postId: string, text: string, attachmentIds: string[] = []) =>
    request<ChatMessage>("POST", `${base(c)}/${postId}/replies`, { clientMessageId: crypto.randomUUID(), text, attachmentIds }, host(c)),
  /** A file for the host's channel (tus, through the host), to attach to a post or reply. */
  upload: (c: ExternalChannel, file: File) => uploadFile({ teamId: c.teamId, channelId: c.channelId, hostId: c.hostId }, file),
  /** A file of the channel's messages, opened through the host. */
  open: (c: ExternalChannel, fileId: string) => fileObjectUrl(fileId, c.hostId),
  edit: (c: ExternalChannel, postId: string, messageId: string, text: string) =>
    request<ChatMessage>("PUT", `${base(c)}/${postId}/messages/${messageId}`, { text }, host(c)),
  remove: (c: ExternalChannel, postId: string, messageId: string) =>
    request<ChatMessage>("DELETE", `${base(c)}/${postId}/messages/${messageId}`, undefined, host(c)),
  react: (c: ExternalChannel, postId: string, messageId: string, emoji: string, present: boolean) =>
    request<ChatMessage>("PUT", `${base(c)}/${postId}/messages/${messageId}/reactions`, { emoji, present }, host(c)),
  /** All the person's activity there, newest first (T-675), read through the host. */
  activity: (c: ExternalChannel) => request<ActivityEntry[]>("GET", "/api/v1/activity?limit=100", undefined, host(c)),
  /** The person's unread activity there (mentions, replies) — kept by the host, read through it (T-073). */
  unread: (c: ExternalChannel) => request<{ id: string; channelId: string | null }[]>("GET", "/api/v1/activity?filter=1&limit=100", undefined, host(c)),
  markRead: (c: ExternalChannel) => request<unknown>("POST", `/api/v1/activity/channels/${c.channelId}/read`, undefined, host(c)),
  /** A meeting of the channel (T-073): join from its post, then the room's ticket — both through the host. */
  joinMeeting: (c: ExternalChannel, postId: string) =>
    request<{ postId: string; meetingId: string; title: string; call: { id: string } }>("POST", `${base(c)}/${postId}/join-meeting`, undefined, host(c)),
  ticket: (c: { hostId: string }, callId: string) => request<CallTicket>("POST", `/api/v1/calls/${callId}/ticket`, undefined, host(c)),
  reportQuality: (c: { hostId: string }, callId: string, summary: unknown) =>
    request<boolean>("POST", `/api/v1/calls/${callId}/quality`, summary, host(c)),
  /** Teams of other organisations a channel is shared with (T-073): invited through their owner, accepted at home, approved here. */
  teamShares: (teamId: string, channelId: string) => request<ExternalTeamShare[]>("GET", `/api/v1/teams/${teamId}/channels/${channelId}/external-shares`),
  inviteTeam: (teamId: string, channelId: string, address: string) =>
    request<ExternalTeamShare[]>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/external-shares`, { address }),
  approveTeam: (teamId: string, channelId: string, shareId: string) =>
    request<ExternalTeamShare[]>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/external-shares/${shareId}/approve`),
  removeTeam: (teamId: string, channelId: string, shareId: string) =>
    request<ExternalTeamShare[]>("DELETE", `/api/v1/teams/${teamId}/channels/${channelId}/external-shares/${shareId}`),
  /** At home: invites waiting for me as a team owner; I answer through the host. */
  invites: () => request<ExternalTeamInvite[]>("GET", "/api/v1/external-channel-invites"),
  acceptInvite: (i: ExternalTeamInvite, teamId: string) => request<unknown>("POST",
    `/api/v1/teams/${i.teamId}/channels/${i.channelId}/external-shares/${i.shareId}/accept`, { teamId }, { "X-BlueChat-Host": i.hostId }),
  declineInvite: (i: ExternalTeamInvite) => request<unknown>("POST",
    `/api/v1/teams/${i.teamId}/channels/${i.channelId}/external-shares/${i.shareId}/decline`, undefined, { "X-BlueChat-Host": i.hostId }),
  /** The host's channel owner adds someone of another organisation by e-mail address. */
  addMember: (teamId: string, channelId: string, address: string) =>
    request<PrivateChannelMember[]>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/external-members`, { address }),
};
