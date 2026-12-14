import { api } from "../../api/client";
import { useSession } from "../../store/session";

/**
 * "Show message previews for chats and team names for channels" (T-359, T-504; Microsoft Support "Preview messages in Microsoft Teams",
 * read 2026-12-14): on by default with comfortable spacing, off by default when compact or when chats and channels share one list
 * (T-505: "turned off by default in the combined chat, teams, and channels view"), and the person's own choice either way.
 */
export function useListPreviews(): boolean {
  return useSession((state) => state.settings.chatListPreviews
    ?? (state.settings.density !== "compact" && state.settings.chatLayout !== "combined"));
}

/** Turns the list's previews on or off from the list itself (T-505, "Customize view"), saved with the other settings. */
export function toggleListPreviews(shown: boolean): void {
  const { settings, setSettings } = useSession.getState();
  const next = { ...settings, chatListPreviews: !shown };
  setSettings(next);
  void api.saveSettings(next).then(setSettings).catch(() => setSettings(settings));
}
