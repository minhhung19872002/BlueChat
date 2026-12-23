import { ActivityKind, type ActivityEntry } from "./types";

const TEXT_KEYS: Record<number, string> = {
  [ActivityKind.Mention]: "mention", [ActivityKind.TeamMention]: "teamMention", [ActivityKind.ChannelMention]: "channelMention",
  [ActivityKind.TagMention]: "tagMention", [ActivityKind.EveryoneMention]: "everyoneMention", [ActivityKind.Reply]: "reply",
  [ActivityKind.Reaction]: "reaction", [ActivityKind.AddedToTeam]: "addedToTeam", [ActivityKind.MadeTeamOwner]: "madeTeamOwner",
  [ActivityKind.NewPost]: "newPost", [ActivityKind.ThreadReply]: "threadReply", [ActivityKind.MissedCall]: "missedCall",
  [ActivityKind.MeetingInvite]: "meetingInvite", [ActivityKind.TeamJoinRequest]: "teamJoinRequest", [ActivityKind.AppNotification]: "appNotification", [ActivityKind.Reminder]: "reminder",
  [ActivityKind.MeetingForwarded]: "meetingForwarded", [ActivityKind.AddedAsDelegate]: "addedAsDelegate",
  [ActivityKind.MeetingUpdated]: "meetingUpdated", [ActivityKind.MeetingCancelled]: "meetingCancelled", [ActivityKind.MeetingStarted]: "meetingStarted",
  [ActivityKind.TeamExpiring]: "teamExpiring", [ActivityKind.RecapShared]: "recapShared", [ActivityKind.RecapAccessRequested]: "recapAccessRequested",
  [ActivityKind.RecordingShared]: "recordingShared",
};

/** What an entry says, in the feed and in its notification alike: the key under "activity.text", and what it names (BUG-201). */
export function activityText(entry: Pick<ActivityEntry, "kind" | "detail" | "place">): { key: string; values: { place: string; emoji: string; title: string } } {
  const detail = entry.detail ?? "";
  const values = { place: entry.place ?? "", emoji: detail, title: detail };
  if (entry.kind !== ActivityKind.MeetingResponse) return { key: `activity.text.${TEXT_KEYS[entry.kind] ?? "other"}`, values };
  // An answer to my meeting (T-549): "1|Title" — which answer, and the meeting's title.
  const [answer, ...rest] = detail.split("|");
  const key = answer === "1" ? "meetingAccepted" : answer === "2" ? "meetingTentative" : answer === "3" ? "meetingDeclined" : answer === "4" ? "meetingFollowed" : "other";
  return { key: `activity.text.${key}`, values: { ...values, title: rest.join("|") } };
}
