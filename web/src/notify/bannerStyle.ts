import { notification } from "antd";
import { useEffect } from "react";
import { bannersHost } from "../desktop/bridge";
import { useSession } from "../store/session";

/** Where banners show and how big they are (T-570; Microsoft Support "Manage notifications in Microsoft Teams", read 2026-12-15:
 * "Position on the screen": "Bottom right, Top right, Bottom left or Top left"; preview size "Comfy or Compact"). */
export const BANNER_POSITIONS = ["bottomRight", "topRight", "bottomLeft", "topLeft"] as const;
export type BannerPosition = (typeof BANNER_POSITIONS)[number];

export function applyBannerStyle(position: BannerPosition | undefined, size: "comfy" | "compact" | undefined) {
  const placement = position && BANNER_POSITIONS.includes(position) ? position : "bottomRight";
  notification.config({ placement });
  bannersHost(placement, size === "compact");
  document.body.classList.toggle("bc-banners-compact", size === "compact");
}

/** Keeps every banner where and as big as I chose. */
export function useBannerStyle() {
  const position = useSession((s) => s.settings?.bannerPosition);
  const size = useSession((s) => s.settings?.bannerSize);
  useEffect(() => applyBannerStyle(position, size), [position, size]);
}
