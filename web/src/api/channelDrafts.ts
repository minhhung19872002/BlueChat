import { request } from "./client";
import { DRAFT_DEVICE, nextDraftRevision } from "./draftRevision";

/** What I have written in a channel and not sent (T-943): a new post when `postId` is null, otherwise a reply in that post. */
export interface ChannelDraft {
  teamId: string;
  channelId: string;
  postId: string | null;
  teamName: string;
  channelName: string;
  /** The subject of the post a reply is for, or the start of its text. */
  postTitle: string | null;
  subject: string | null;
  text: string;
  html: string | null;
  updatedAt: string;
  /** Attached files still there to send, and what was chosen for a new post (T-966). */
  files?: { id: string; name: string }[] | null;
  announcementColor?: string | null;
  banner?: { id: string; name: string } | null;
  alsoIn?: string[] | null;
  /** Only the writer and moderators may reply (T-987). */
  repliesLimited?: boolean;
  importance?: number;
}

export const CHANNEL_DRAFTS_KEY = ["channel-drafts"] as const;

export const channelDraftsApi = {
  list: () => request<ChannelDraft[]>("GET", "/api/v1/teams/drafts"),
  /** Without text, subject and files the draft is removed. */
  save: (teamId: string, channelId: string, postId: string | null, draft: { subject?: string | null; text: string; html?: string | null;
    files?: { id: string }[]; color?: string | null; banner?: { id: string } | null; alsoIn?: string[]; repliesLimited?: boolean; importance?: number }) =>
    request<{ saved: boolean }>("PUT", `/api/v1/teams/${teamId}/channels/${channelId}/draft`,
      { postId, subject: draft.subject || null, text: draft.text, html: draft.html || null, revision: nextDraftRevision(), device: DRAFT_DEVICE,
        fileIds: draft.files?.map((file) => file.id), announcementColor: draft.color, bannerFileId: draft.banner?.id, alsoIn: draft.alsoIn, repliesLimited: draft.repliesLimited, importance: draft.importance }),
};
