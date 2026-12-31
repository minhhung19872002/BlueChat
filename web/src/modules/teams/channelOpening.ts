/**
 * Where a channel opens (T-1046; Microsoft 365 Roadmap 579890, as archived on mc.merill.net, read 2026-12-31: "Choose to open Teams channels at
 * your last read message instead of the most recent message"). Kept on this device. "auto": at the last read post when the newest are at the
 * bottom (T-471), at the newest when they are on top.
 */
export type ChannelOpening = "auto" | "lastRead" | "newest";
const KEY = "bc.channelOpening";

export function channelOpening(): ChannelOpening {
  try {
    const kept = localStorage.getItem(KEY);
    return kept === "lastRead" || kept === "newest" ? kept : "auto";
  } catch { return "auto"; }
}

export function setChannelOpening(value: ChannelOpening) {
  if (value === "auto") localStorage.removeItem(KEY); else localStorage.setItem(KEY, value);
}

/** Whether a channel opens at the "New messages" line. */
export const opensAtLastRead = (newestFirst: boolean) => {
  const chosen = channelOpening();
  return chosen === "auto" ? !newestFirst : chosen === "lastRead";
};
