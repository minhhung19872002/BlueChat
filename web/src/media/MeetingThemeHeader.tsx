import type { ShownTheme } from "../api/meetingThemes";

/** A meeting theme's brand image and logo above a pre-join or lobby screen (T-606); nothing without a theme. */
export function MeetingThemeHeader({ theme }: { theme: ShownTheme | null }) {
  if (!theme || (!theme.image && !theme.logo)) return null;
  return <div className="bc-meeting-theme" data-testid="meeting-theme">
    {theme.image && <img className="bc-meeting-theme-image" src={theme.image} alt="" />}
    {theme.logo && <img className="bc-meeting-theme-logo" src={theme.logo} alt="" />}
  </div>;
}
