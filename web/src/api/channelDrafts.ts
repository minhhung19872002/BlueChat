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
}

export const CHANNEL_DRAFTS_KEY = ["channel-drafts"] as const;

export const channelDraftsApi = {
  list: () => request<ChannelDraft[]>("GET", "/api/v1/teams/drafts"),
  /** Without text and subject the draft is removed. */
  save: (teamId: string, channelId: string, postId: string | null, draft: { subject?: string | null; text: string; html?: string | null }) =>
    request<{ saved: boolean }>("PUT", `/api/v1/teams/${teamId}/channels/${channelId}/draft`,
      { postId, subject: draft.subject || null, text: draft.text, html: draft.html || null, revision: nextDraftRevision(), device: DRAFT_DEVICE }),
};
