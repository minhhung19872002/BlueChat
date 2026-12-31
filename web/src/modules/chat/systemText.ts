import type { TFunction } from "i18next";
import type { SystemEvent } from "../../api/types";
import { dateFormat } from "../../format";
import { callDuration } from "../../media/duration";
import { roomEvent } from "./roomEvents";
import { TEAM_PERMISSIONS } from "../teams/teamPermissions";

/** "membersCanMentionTeam=on,…" in words (T-919); a setting this version does not know is left out. */
const settingChanges = (title: string, t: TFunction) => title.split(",").flatMap((change) => {
  const [key, value] = change.split("=");
  const label = TEAM_PERMISSIONS.find(([name]) => name === key)?.[1];
  return label ? [`${t(label)}: ${t(value === "on" ? "chat.system.on" : "chat.system.off")}`] : [];
}).join("; ");

const clockTime = (at: string | undefined, t: TFunction) => at ? dateFormat(t("chat.system.locale"), { hour: "2-digit", minute: "2-digit" }).format(new Date(at)) : "";

/** A system message in the reader's language (chat lines and the notices of a channel); `mine`: what the reader did themselves. */
export function systemText(event: SystemEvent, person: (userId: string) => string, t: TFunction, mine = false): string {
  const values = { actor: event.actorName ?? person(event.actorId), people: event.userIds.map(person).join(", "), title: event.title ?? "" };
  switch (event.type) {
    case "members.added": return t("chat.system.membersAdded", values);
    case "member.removed": return t("chat.system.memberRemoved", values);
    case "member.left": return t("chat.system.memberLeft", values);
    case "conversation.renamed": return t(event.title ? "chat.system.renamed" : "chat.system.nameRemoved", values);
    case "conversation.imageChanged": return t("chat.system.imageChanged", values);
    case "call.missed": return t(mine ? "chat.system.callUnanswered" : "chat.system.callMissed", values);
    case "call.declined": return t(mine ? "chat.system.callDeclinedMine" : "chat.system.callDeclined", values);
    case "call.ended": return t("chat.system.callEnded", { ...values, duration: callDuration(Number(event.title ?? 0)) });
    case "recording.ready": return t("chat.system.recordingReady", values);
    case "recording.failed": return t("chat.system.recordingFailed", values);
    case "members.autoAdded": return t("chat.system.membersAutoAdded", values);
    case "members.autoRemoved": return t("chat.system.membersAutoRemoved", values);
    case "team.settingsChanged": return t("chat.system.teamSettingsChanged", { ...values, changes: settingChanges(event.title ?? "", t) });
    case "room.checkIn": return t("chat.system.roomCheckIn", { room: roomEvent(event.title)?.room ?? "", at: clockTime(roomEvent(event.title)?.releaseAt, t) });
    case "room.checkedIn": return t("chat.system.roomCheckedIn", { room: roomEvent(event.title)?.room ?? "" });
    case "room.released": return t("chat.system.roomReleased", { room: roomEvent(event.title)?.room ?? "" });
    case "member.joinedByLink": return t("chat.system.memberJoinedByLink", values);
  }
}
