import type { TFunction } from "i18next";
import type { SystemEvent } from "../../api/types";
import { callDuration } from "../../media/duration";

/** A system message in the reader's language (chat lines and the notices of a channel). */
export function systemText(event: SystemEvent, person: (userId: string) => string, t: TFunction): string {
  const values = { actor: person(event.actorId), people: event.userIds.map(person).join(", "), title: event.title ?? "" };
  switch (event.type) {
    case "members.added": return t("chat.system.membersAdded", values);
    case "member.removed": return t("chat.system.memberRemoved", values);
    case "member.left": return t("chat.system.memberLeft", values);
    case "conversation.renamed": return t("chat.system.renamed", values);
    case "conversation.imageChanged": return t("chat.system.imageChanged", values);
    case "call.missed": return t("chat.system.callMissed", values);
    case "call.declined": return t("chat.system.callDeclined", values);
    case "call.ended": return t("chat.system.callEnded", { ...values, duration: callDuration(Number(event.title ?? 0)) });
    case "recording.ready": return t("chat.system.recordingReady", values);
    case "recording.failed": return t("chat.system.recordingFailed", values);
    case "members.autoAdded": return t("chat.system.membersAutoAdded", values);
    case "members.autoRemoved": return t("chat.system.membersAutoRemoved", values);
    case "member.joinedByLink": return t("chat.system.memberJoinedByLink", values);
  }
}
