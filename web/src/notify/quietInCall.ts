import { useActiveCall } from "../media/activeCall";
import { useSession } from "../store/session";

/**
 * "Show notifications during calls and meetings" turned off (T-501; Microsoft Support "Mute notifications during a meeting in Microsoft
 * Teams", read 2026-12-14): while I am in a call, pop-ups and their sounds wait. Calls, meeting start notices and urgent messages still
 * come through; the activity feed and the chat list keep everything.
 */
/** "Mute all notifications (except for calls and meetings)" (T-572). */
export function mutedAll(): boolean {
  return useSession.getState().settings?.muteAllNotifications === true;
}

export function quietInCall(): boolean {
  return useSession.getState().settings?.notificationsDuringCalls === false && useActiveCall.getState().conversationId !== null;
}
