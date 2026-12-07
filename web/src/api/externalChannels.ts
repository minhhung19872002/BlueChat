import { request } from "./client";
import { fileObjectUrl, uploadFile } from "./tus";
import type { CallTicket } from "./calls";
import type { ChannelPost, ChatMessage, PrivateChannelMember } from "./types";

/** A shared channel of another organisation the person is in (T-073, D92); `meId` is the person there, whose messages are theirs. */
export interface ExternalChannel { hostId: string; hostName: string; teamId: string; teamName: string; channelId: string; channelName: string; meId: string }

const base = (c: ExternalChannel) => `/api/v1/teams/${c.teamId}/channels/${c.channelId}/posts`;
// The host organisation is named in a header; there the person acts as themselves, on the channel's posts only.
const host = (c: ExternalChannel) => ({ "X-BlueChat-Host": c.hostId });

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
  /** The person's unread activity there (mentions, replies) — kept by the host, read through it (T-073). */
  unread: (c: ExternalChannel) => request<{ id: string; channelId: string | null }[]>("GET", "/api/v1/activity?filter=1&limit=100", undefined, host(c)),
  markRead: (c: ExternalChannel) => request<unknown>("POST", `/api/v1/activity/channels/${c.channelId}/read`, undefined, host(c)),
  /** A meeting of the channel (T-073): join from its post, then the room's ticket — both through the host. */
  joinMeeting: (c: ExternalChannel, postId: string) =>
    request<{ postId: string; meetingId: string; title: string; call: { id: string } }>("POST", `${base(c)}/${postId}/join-meeting`, undefined, host(c)),
  ticket: (c: ExternalChannel, callId: string) => request<CallTicket>("POST", `/api/v1/calls/${callId}/ticket`, undefined, host(c)),
  reportQuality: (c: ExternalChannel, callId: string, summary: unknown) =>
    request<boolean>("POST", `/api/v1/calls/${callId}/quality`, summary, host(c)),
  /** The host's channel owner adds someone of another organisation by e-mail address. */
  addMember: (teamId: string, channelId: string, address: string) =>
    request<PrivateChannelMember[]>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/external-members`, { address }),
};
