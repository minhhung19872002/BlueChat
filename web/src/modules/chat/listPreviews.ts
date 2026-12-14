import { useSession } from "../../store/session";

/**
 * "Show message previews for chats and team names for channels" (T-359, T-504; Microsoft Support "Preview messages in Microsoft Teams",
 * read 2026-12-14): on by default with comfortable spacing, off by default when compact, and the person's own choice either way.
 */
export function useListPreviews(): boolean {
  return useSession((state) => state.settings.chatListPreviews ?? state.settings.density !== "compact");
}
