/**
 * The tab each channel was left on (T-910; Microsoft Support "What's new in Microsoft Teams", June 2026, read 2026-12-22: "Teams now
 * preserves your chat layout and open panels when you navigate between conversations"), on this device, for the most recent channels.
 */
const KEY = "bc.channelLeftAs";
const KEPT = 200;

function read(): Map<string, string> {
  try {
    const kept: unknown = JSON.parse(localStorage.getItem(KEY) ?? "[]");
    return new Map(Array.isArray(kept) ? kept.filter((item): item is [string, string] => Array.isArray(item) && typeof item[0] === "string" && typeof item[1] === "string") : []);
  } catch {
    return new Map();
  }
}

export const channelLeftOn = (channelId: string): string | undefined => read().get(channelId);

export function keepChannelTab(channelId: string, tab: string): void {
  const all = read();
  all.delete(channelId);
  // Posts is where a channel opens anyway.
  if (tab !== "posts") all.set(channelId, tab);
  while (all.size > KEPT) all.delete(all.keys().next().value!);
  try { localStorage.setItem(KEY, JSON.stringify([...all])); } catch { /* storage full or off: the channel opens on its posts */ }
}
