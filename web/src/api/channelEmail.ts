import { request } from "./client";

export type ChannelEmailSenders = "Anyone" | "Organization" | "Domains";

/** A channel's e-mail address (T-754); `available` when the organisation allows e-mail to channels. */
export interface ChannelEmail {
  address: string | null;
  senders: ChannelEmailSenders;
  domains: string[];
  available: boolean;
  youMayManage: boolean;
}

const base = (teamId: string, channelId: string) => `/api/v1/teams/${teamId}/channels/${channelId}/email`;

export const channelEmailApi = {
  get: (teamId: string, channelId: string) => request<ChannelEmail>("GET", base(teamId, channelId)),
  create: (teamId: string, channelId: string) => request<ChannelEmail>("POST", base(teamId, channelId)),
  setSenders: (teamId: string, channelId: string, senders: ChannelEmailSenders, domains: string[]) =>
    request<ChannelEmail>("PUT", `${base(teamId, channelId)}/senders`, { senders, domains }),
  remove: (teamId: string, channelId: string) => request<ChannelEmail>("DELETE", base(teamId, channelId)),
};
