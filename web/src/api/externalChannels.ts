import { request } from "./client";
import type { ChannelPost, ChatMessage, PrivateChannelMember } from "./types";

/** A shared channel of another organisation the person is in (T-073, D92). */
export interface ExternalChannel { hostId: string; hostName: string; teamId: string; teamName: string; channelId: string; channelName: string }

const base = (c: ExternalChannel) => `/api/v1/teams/${c.teamId}/channels/${c.channelId}/posts`;
// The host organisation is named in a header; there the person acts as themselves, on the channel's posts only.
const host = (c: ExternalChannel) => ({ "X-BlueChat-Host": c.hostId });

export const externalChannelsApi = {
  list: () => request<ExternalChannel[]>("GET", "/api/v1/external-channels"),
  members: (c: ExternalChannel) => request<PrivateChannelMember[]>("GET", `/api/v1/teams/${c.teamId}/channels/${c.channelId}/members`, undefined, host(c)),
  posts: (c: ExternalChannel) => request<ChannelPost[]>("GET", `${base(c)}?limit=50`, undefined, host(c)),
  post: (c: ExternalChannel, text: string) =>
    request<ChannelPost>("POST", base(c), { clientMessageId: crypto.randomUUID(), subject: null, text }, host(c)),
  reply: (c: ExternalChannel, postId: string, text: string) =>
    request<ChatMessage>("POST", `${base(c)}/${postId}/replies`, { clientMessageId: crypto.randomUUID(), text }, host(c)),
  /** The host's channel owner adds someone of another organisation by e-mail address. */
  addMember: (teamId: string, channelId: string, address: string) =>
    request<PrivateChannelMember[]>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/external-members`, { address }),
};
