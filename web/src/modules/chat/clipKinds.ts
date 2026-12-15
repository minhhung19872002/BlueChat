import { useSession } from "../../store/session";

/** The clips my messaging policy lets me send in a chat or a channel (T-633): video (and screen) clips, and audio clips. */
export function useClipKinds(place: "chat" | "channel"): { video: boolean; audio: boolean } {
  const video = useSession((s) => s.me?.videoMessages) !== false;
  const audioMessages = useSession((s) => s.me?.audioMessages) ?? "ChatsAndChannels";
  return { video, audio: audioMessages === "ChatsAndChannels" || (audioMessages === "ChatsOnly" && place === "chat") };
}
