import { accessToken } from "../auth/auth";
import { config } from "../config";

/** The activity badge count. Kept apart from client.ts so the app shell does not load the whole client. */
export async function activityBadgeCount(): Promise<number> {
  const token = await accessToken();
  const response = await fetch(`${config().apiUrl}/api/v1/activity/badge`, { headers: token ? { Authorization: `Bearer ${token}` } : {} });
  if (!response.ok) throw new Error(`http_${response.status}`);
  return ((await response.json()) as { data: { count: number } }).data.count;
}
