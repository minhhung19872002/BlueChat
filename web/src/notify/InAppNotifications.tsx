import { notification } from "antd";
import { useEffect } from "react";
import { useTranslation } from "react-i18next";
import { useLocation, useNavigate } from "react-router-dom";
import { latestActivity } from "../api/activityBadge";
import { onEvent } from "../realtime/gateway";
import { useSession } from "../store/session";
import { playChime } from "./chime";

const TEXT_KEYS: Record<number, string> = {
  0: "mention", 1: "teamMention", 2: "channelMention", 3: "tagMention", 4: "everyoneMention", 5: "reply", 6: "reaction", 7: "addedToTeam", 8: "madeTeamOwner", 9: "newPost", 10: "threadReply",
};

/** T-094: while BlueChat is open, new activity shows as a notification in the app (not on the Activity page itself),
 * with a sound when the person keeps it on. Quiet time (T-095) concerns pushes only: in the app it still shows. */
export function InAppNotifications() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const location = useLocation();
  const sound = useSession((state) => state.settings.notificationSound ?? true);
  useEffect(() => onEvent((event) => {
    if (event.type !== "activity.new" || location.pathname.startsWith("/activity")) return;
    void latestActivity().then((entry) => {
      if (!entry) return;
      if (sound) playChime();
      notification.open({
        key: entry.id,
        message: t(`activity.text.${TEXT_KEYS[entry.kind] ?? "other"}`, { name: entry.actorName ?? t("posts.someone"), place: entry.place ?? "", emoji: entry.detail ?? "" }),
        description: [entry.place, entry.preview].filter(Boolean).join(" — "),
        placement: "bottomRight",
        onClick: () => { notification.destroy(entry.id); navigate("/activity"); },
      });
    }).catch(() => undefined);
  }), [location.pathname, navigate, sound, t]);
  return null;
}
