import { isNoteMention } from "./activityText";
import { ActivityKind, type ActivityEntry } from "./types";

export const MEETING_KINDS = new Set<number>([ActivityKind.MeetingInvite, ActivityKind.MeetingForwarded, ActivityKind.MeetingResponse, ActivityKind.MeetingUpdated,
  ActivityKind.MeetingCancelled, ActivityKind.RoomReleased, ActivityKind.RecapShared, ActivityKind.RecapAccessRequested]);

/** What of an entry says where it happened. */
type ActivityTargetEntry = Pick<ActivityEntry, "kind"> & Partial<ActivityEntry>;

/** Where an entry leads: a chat at the message, a channel post, or a team. */
export function activityTarget(entry: ActivityTargetEntry): string | null {
  // A recap shared with me (T-881) opens that recap.
  // A recording shared with me (T-883): its player.
  if (entry.kind === ActivityKind.RecordingShared && entry.recordingId) return `/recordings/${entry.recordingId}`;
  if ((entry.kind === ActivityKind.RecapShared || entry.kind === ActivityKind.RecapAccessRequested) && entry.meetingId) return `/calendar?recap=${entry.meetingId}`;
  if (isNoteMention(entry)) return `/calendar?notes=${entry.meetingId}`;
  if (MEETING_KINDS.has(entry.kind)) return "/calendar";
  // Made someone's delegate (T-530): where the people I take calls for are listed.
  if (entry.kind === ActivityKind.AddedAsDelegate) return "/settings";
  if (entry.channelId && entry.teamId) {
    const post = entry.postId ? `&post=${entry.postId}` : "";
    return `/teams?team=${entry.teamId}&channel=${entry.channelId}${post}`;
  }
  // Mentioned in a group chat's notes (T-1023), not in a message: the notes open beside the chat.
  if (entry.kind === ActivityKind.Mention && entry.conversationId && !entry.messageId) return `/chat?c=${entry.conversationId}&notes=1`;
  if (entry.conversationId) return `/chat?c=${entry.conversationId}${entry.sequence != null ? `&s=${entry.sequence}` : ""}${entry.messageId ? `&m=${entry.messageId}` : ""}`;
  if (entry.teamId) return `/teams?team=${entry.teamId}`;
  return null;
}
