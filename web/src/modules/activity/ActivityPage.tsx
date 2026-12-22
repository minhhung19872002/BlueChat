import { useQuery, useQueryClient } from "@tanstack/react-query";
import { PersonCardProvider } from "../../presence/PersonCard";
import { usePersonActions } from "../../presence/usePersonActions";
import { useEffect, useMemo, useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router-dom";
import { api } from "../../api/client";
import { ActivityKind, type ActivityEntry, type UserEvent } from "../../api/types";
import { ACTIVITY_SEEN_EVENT } from "../../layout/ActivityBadge";
import { onEvent } from "../../realtime/gateway";
import { useSession } from "../../store/session";
import { OtherOrgsActivity } from "./OtherOrgsActivity";
import { ActivityWorkspace, type ActivityItem, type ActivityKind as ViewKind } from "./ActivityWorkspace";
import { activityTarget, MEETING_KINDS } from "../../api/activityTarget";

const activityKey = ["activity"] as const;


function viewKind(kind: number): ViewKind {
  if (kind === ActivityKind.TagMention) return "tagMention";
  if (kind <= ActivityKind.EveryoneMention) return "mention";
  if (kind === ActivityKind.Reply || kind === ActivityKind.ThreadReply) return "reply";
  if (kind === ActivityKind.Reaction) return "reaction";
  if (kind === ActivityKind.MissedCall || kind === ActivityKind.AddedAsDelegate) return "call";
  if (MEETING_KINDS.has(kind) || kind === ActivityKind.RecordingShared) return "meeting";
  return "other";
}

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

/** An answer to my meeting (T-549): "1|Title" — which answer, and the meeting's title. */
function responseText(entry: ActivityEntry): { key: string; title: string } {
  const [answer, ...rest] = (entry.detail ?? "").split("|");
  const key = answer === "1" ? "meetingAccepted" : answer === "2" ? "meetingTentative" : answer === "3" ? "meetingDeclined" : answer === "4" ? "meetingFollowed" : "other";
  return { key, title: rest.join("|") };
}


/** The activity feed (spec 8.4): opening it clears the badge; entries open where they happened. */
export default function ActivityPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const feed = useQuery({ queryKey: activityKey, queryFn: api.activity });
  // Activity kept for me by other organisations (T-675); guests have no shared channels of their own elsewhere.
  const isGuest = useSession((state) => state.me?.isGuest) === true;
  useEffect(() => {
    void api.activitySeen().then(() => window.dispatchEvent(new Event(ACTIVITY_SEEN_EVENT))).catch(() => undefined);
  }, []);
  useEffect(() => onEvent((event: UserEvent) => {
    if (event.type !== "activity.new") return;
    void queryClient.invalidateQueries({ queryKey: activityKey });
    // The feed is open: what arrives now is seen.
    void api.activitySeen().then(() => window.dispatchEvent(new Event(ACTIVITY_SEEN_EVENT))).catch(() => undefined);
  }), [queryClient]);
  const entries = useMemo(() => feed.data ?? [], [feed.data]);
  const items: ActivityItem[] = useMemo(() => entries.map((entry) => ({
    id: entry.id,
    kind: viewKind(entry.kind),
    title: entry.kind === ActivityKind.MeetingResponse
      ? t(`activity.text.${responseText(entry).key}`, { name: entry.actorName ?? t("posts.someone"), title: responseText(entry).title })
      : t(`activity.text.${TEXT_KEYS[entry.kind] ?? "other"}`, { name: entry.actorName ?? t("posts.someone"), place: entry.place ?? "", emoji: entry.detail ?? "", title: entry.detail ?? "" }),
    description: [entry.place, entry.preview].filter(Boolean).join(" — "),
    occurredAt: entry.createdAt,
    read: entry.read,
    ...(entry.actorId && entry.actorName ? { actor: { userId: entry.actorId, name: entry.actorName } } : {}),
  })), [entries, t]);
  const reload = () => queryClient.invalidateQueries({ queryKey: activityKey });
  const personActions = usePersonActions();
  const markRead = async (id: string) => { await api.activityRead(id, true); await reload(); };
  return <PersonCardProvider actions={personActions}>{!isGuest && <OtherOrgsActivity />}<ActivityWorkspace items={items} selectedId={selectedId} unavailable={feed.isError}
    onSelect={(id) => { setSelectedId(id); if (!entries.find((entry) => entry.id === id)?.read) void markRead(id); }}
    onMarkRead={(id) => void markRead(id)}
    onMarkAllRead={() => void api.activityReadAll().then(reload)}
    onSettings={() => navigate({ pathname: "/settings", hash: "#notifications" })}
    onOpen={(id) => { const entry = entries.find((item) => item.id === id); const target = entry && activityTarget(entry); if (target) navigate(target); }} /></PersonCardProvider>;
}
