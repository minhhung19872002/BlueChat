import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { activityBadgeCount } from "../api/activityBadge";
import { onEvent } from "../realtime/gateway";
import { badgeHost } from "../desktop/bridge";

/** Opening the feed clears the badge everywhere on the page. */
export const ACTIVITY_SEEN_EVENT = "bc-activity-seen";
/** One entry was read outside the feed (opened from its notification): the count is asked again. */
export const ACTIVITY_BADGE_REFRESH = "bc-activity-badge";

/** New activity since the feed was last opened ("clears when you navigate to the activity app"). */
export function ActivityBadge() {
  const { t } = useTranslation();
  const [count, setCount] = useState(0);
  useEffect(() => {
    let live = true;
    const load = async () => {
      try {
        const value = await activityBadgeCount();
        if (live) setCount(value);
      } catch {
        // The badge is a hint; the feed itself shows what is there.
      }
    };
    void load();
    const off = onEvent((event) => { if (event.type === "activity.new") void load(); });
    const seen = () => setCount(0);
    const again = () => void load();
    window.addEventListener(ACTIVITY_SEEN_EVENT, seen);
    window.addEventListener(ACTIVITY_BADGE_REFRESH, again);
    window.addEventListener("bc:connected", again); // what came while not connected (BUG-180)
    return () => { live = false; off(); window.removeEventListener(ACTIVITY_SEEN_EVENT, seen); window.removeEventListener(ACTIVITY_BADGE_REFRESH, again); window.removeEventListener("bc:connected", again); };
  }, []);
  // The desktop app shows it in its title and tray too (docs/00 D69).
  useEffect(() => badgeHost(count), [count]);
  return count > 0 ? <span className="bc-rail-badge" aria-label={t("activity.badge", { count })}>{count > 99 ? "99+" : count}</span> : null;
}
