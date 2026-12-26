import { useSyncExternalStore } from "react";
import type { CloudFile } from "./CloudFilePicker";

// Files attached in a chat and not sent (T-967). A chat's files are uploaded only when the message is sent, so until then they are held
// here, in this window: going to another chat and back finds them again, and closing the page with some left asks first.

interface Held { files: File[]; cloud: CloudFile[] }
const NONE: Held = { files: [], cloud: [] };
const held = new Map<string, Held>();
let names: ReadonlyMap<string, string> = new Map();
const listeners = new Set<() => void>();
const subscribe = (listener: () => void) => { listeners.add(listener); return () => { listeners.delete(listener); }; };

const ask = (event: BeforeUnloadEvent) => { event.preventDefault(); };

export const heldFiles = (chatId: string | undefined): Held => (chatId ? held.get(chatId) : undefined) ?? NONE;

export function holdFiles(chatId: string | undefined, files: File[], cloud: CloudFile[]): void {
  if (!chatId) return;
  if (files.length + cloud.length > 0) held.set(chatId, { files, cloud });
  else held.delete(chatId);
  names = new Map([...held].map(([id, one]) => [id, [...one.files, ...one.cloud].map((file) => file.name).join(", ")]));
  listeners.forEach((listener) => listener());
  window.removeEventListener("beforeunload", ask);
  if (held.size > 0) window.addEventListener("beforeunload", ask);
}

/** The names of the files waiting in each chat, for the chat list's "Draft: ..." (T-971). */
export const useHeldNames = (): ReadonlyMap<string, string> => useSyncExternalStore(subscribe, () => names, () => names);
