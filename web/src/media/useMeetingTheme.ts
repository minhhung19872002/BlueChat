import { useEffect, useState } from "react";
import { meetingThemesApi, type MeetingTheme, type ShownTheme, type ThemeImageKind } from "../api/meetingThemes";

/** The theme of a meeting's chat with its images, for its pre-join screen, lobby and call; null when none or not a meeting. */
export function useMeetingTheme(conversationId: string | null | undefined): ShownTheme | null {
  const [shown, setShown] = useState<ShownTheme | null>(null);
  useEffect(() => {
    setShown(null);
    if (!conversationId) return;
    let live = true;
    const urls: string[] = [];
    const load = async (theme: MeetingTheme, kind: ThemeImageKind) => {
      if (!theme[kind]) return null;
      const url = await meetingThemesApi.image(theme.id, kind).catch(() => null);
      if (url) urls.push(url);
      return url;
    };
    void meetingThemesApi.applied(conversationId).then(async (theme) => {
      if (!theme) return;
      const [logo, image] = await Promise.all([load(theme, "logo"), load(theme, "image")]);
      if (live) setShown({ name: theme.name, color: theme.color, logo, image });
    }).catch(() => undefined);
    return () => { live = false; urls.forEach((url) => URL.revokeObjectURL(url)); };
  }, [conversationId]);
  return shown;
}
