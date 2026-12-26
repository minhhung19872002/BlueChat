import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { TEAMS_BADGE_REFRESH, teamsBadgeCount } from "../api/activityBadge";
import { isFollowedActivity } from "../api/types";
import { onEvent } from "../realtime/gateway";

/** The Teams app's count on the rail (T-092): channels with an unread @mention of me or my tag, and unread followed threads. */
export function TeamsBadge() {
  const { t } = useTranslation();
  const [count, setCount] = useState(0);
  useEffect(() => {
    let live = true;
    let timer: number | null = null;
    const load = () => {
      if (timer !== null) return;
      timer = window.setTimeout(() => {
        timer = null;
        void teamsBadgeCount().then((value) => { if (live) setCount(value); }).catch(() => undefined);
      }, 400);
    };
    load();
    const off = onEvent((event) => { if (event.type === "activity.new" || isFollowedActivity(event)) load(); });
    window.addEventListener(TEAMS_BADGE_REFRESH, load);
    window.addEventListener("bc:connected", load); // what came while not connected (BUG-180)
    return () => { live = false; off(); window.removeEventListener(TEAMS_BADGE_REFRESH, load); window.removeEventListener("bc:connected", load); if (timer !== null) window.clearTimeout(timer); };
  }, []);
  return count > 0 ? <span className="bc-rail-badge" aria-label={t("teams.badge", { count })}>{count > 99 ? "99+" : count}</span> : null;
}
