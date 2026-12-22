import { useSession } from "../../store/session";

/** BlueChat's own apps (server: BuiltInApps); an app permission policy may block some of them (T-237, docs/00 D73). */
export const BUILT_IN_APPS = ["incomingWebhook", "outgoingWebhook", "website", "polls", "workflows"] as const;
export type BuiltInApp = (typeof BUILT_IN_APPS)[number];

/** Whether the signed-in person may use the app: entry points of a blocked app are not offered (the server refuses them too). */
export function useAppAllowed(app: BuiltInApp): boolean {
  return useSession((s) => !(s.me?.blockedApps ?? []).includes(app));
}
