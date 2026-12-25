import type { CloudFile } from "./CloudFilePicker";

// Files attached in a chat and not sent (T-967). A chat's files are uploaded only when the message is sent, so until then they are held
// here, in this window: going to another chat and back finds them again, and closing the page with some left asks first.

interface Held { files: File[]; cloud: CloudFile[] }
const NONE: Held = { files: [], cloud: [] };
const held = new Map<string, Held>();

const ask = (event: BeforeUnloadEvent) => { event.preventDefault(); };

export const heldFiles = (chatId: string | undefined): Held => (chatId ? held.get(chatId) : undefined) ?? NONE;

export function holdFiles(chatId: string | undefined, files: File[], cloud: CloudFile[]): void {
  if (!chatId) return;
  if (files.length + cloud.length > 0) held.set(chatId, { files, cloud });
  else held.delete(chatId);
  window.removeEventListener("beforeunload", ask);
  if (held.size > 0) window.addEventListener("beforeunload", ask);
}
