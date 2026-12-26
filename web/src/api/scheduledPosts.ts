import { request } from "./client";

/** A post, or a reply when `postId` is set, that I scheduled in a channel (T-986); status 0 waits, 2 could not be sent. */
export interface ScheduledPost {
  id: string;
  teamId: string;
  channelId: string;
  postId: string | null;
  /** Null once I no longer read the channel. */
  teamName: string | null;
  channelName: string | null;
  /** The subject of the post a reply is for, or the start of its text. */
  postTitle: string | null;
  subject: string | null;
  text: string;
  html: string | null;
  sendAt: string;
  status: number;
  failureCode: string | null;
  /** Why it was not sent, in my language. */
  failureReason: string | null;
  announcementColor: string | null;
  files: { id: string; name: string }[];
  alsoToChannel: boolean;
  repliesLimited: boolean;
  importance: number;
}

/** What the compose boxes hand over to be sent later. */
export interface PostToSchedule {
  postId: string | null;
  subject: string | null;
  text: string;
  html: string | null;
  sendAt: string;
  announcementColor?: string | null;
  announcementImageId?: string | null;
  attachmentIds?: string[];
  alsoToChannel?: boolean;
  /** Only the writer and moderators may reply (T-987). */
  repliesLimited?: boolean;
  importance?: number;
}

export const SCHEDULED_POSTS_KEY = ["scheduled-posts"] as const;

export const scheduledPostsApi = {
  list: () => request<ScheduledPost[]>("GET", "/api/v1/teams/scheduled"),
  schedule: (teamId: string, channelId: string, post: PostToSchedule) =>
    request<ScheduledPost>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/scheduled`, post),
  update: (id: string, subject: string | null, text: string, html: string | null, sendAt: string) =>
    request<ScheduledPost>("PUT", `/api/v1/teams/scheduled/${id}`, { subject, text, html, sendAt }),
  sendNow: (id: string, dlpOverrideReason?: string) => request<{ messageId: string }>("POST", `/api/v1/teams/scheduled/${id}/send`, { dlpOverrideReason }),
  remove: (id: string) => request<{ deleted: boolean }>("DELETE", `/api/v1/teams/scheduled/${id}`),
};
