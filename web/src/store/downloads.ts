import { create } from "zustand";
import { fileObjectUrl, filesZipUrl, type FilesZip } from "../api/tus";
import { markFileOpened } from "../api/fileOpens";

/**
 * The files this session downloaded (T-323; Microsoft Support "What's new in Microsoft Teams", June 2026, read 2026-12-13: the download
 * manager in the title bar, or by a keyboard shortcut, lets you follow downloads while working). The list is kept on the device for
 * the person who downloaded (so it is still there after a reload, and not shown to someone else signing in there); the bytes are
 * fetched with the person's session and handed to the browser, which saves them.
 */
export interface DownloadEntry { id: string; fileId: string; name: string; startedAt: number; state: "downloading" | "done" | "failed";
  /** Several files and folders as one ZIP (T-1004) instead of `fileId`, which is then empty. */
  zip?: FilesZip }

interface DownloadsState {
  entries: DownloadEntry[];
  /** The panel in the top bar is open. */
  open: boolean;
  setOpen: (open: boolean) => void;
  remove: (id: string) => void;
  clear: () => void;
}

/** At most this many downloads are listed; older ones drop off. */
export const MAX_DOWNLOADS = 30;

export const useDownloads = create<DownloadsState>((set) => ({
  entries: [],
  open: false,
  setOpen: (open) => set({ open }),
  remove: (id) => set((state) => ({ entries: state.entries.filter((entry) => entry.id !== id) })),
  // Downloads still going stay.
  clear: () => set((state) => ({ entries: state.entries.filter((entry) => entry.state === "downloading") })),
}));

const storageKey = (userId: string) => `bc.downloads.${userId}`;
let keptFor: string | null = null;

/** Shows the list kept on this device for this person, and keeps it from now on; a download cut off by leaving the page counts as failed. */
export function keepDownloadsFor(userId: string | null) {
  if (userId === keptFor) return;
  keptFor = userId;
  let entries: DownloadEntry[] = [];
  if (userId) {
    try {
      const kept: unknown = JSON.parse(localStorage.getItem(storageKey(userId)) ?? "[]");
      if (Array.isArray(kept)) entries = kept.filter((item): item is DownloadEntry => typeof item?.id === "string" && typeof item?.fileId === "string"
        && typeof item?.name === "string" && typeof item?.startedAt === "number" && ["downloading", "done", "failed"].includes(item?.state))
        .map((entry) => entry.state === "downloading" ? { ...entry, state: "failed" as const } : entry).slice(0, MAX_DOWNLOADS);
    } catch { /* unreadable: start empty */ }
  }
  useDownloads.setState({ entries });
}

useDownloads.subscribe((state, before) => {
  if (!keptFor || state.entries === before.entries) return;
  try { localStorage.setItem(storageKey(keptFor), JSON.stringify(state.entries)); } catch { /* storage full or off: the page still lists them */ }
});

const update = (id: string, change: Partial<DownloadEntry>) =>
  useDownloads.setState((state) => ({ entries: state.entries.map((entry) => entry.id === id ? { ...entry, ...change } : entry) }));

/** Fetches a file and has the browser save it, listing it in the download manager; rejects when the file could not be fetched. */
export async function downloadFile(fileId: string, name: string): Promise<void> {
  markFileOpened(fileId);
  await save({ fileId, name }, async () => ({ url: await fileObjectUrl(fileId), name }));
}

/** Files and folders of a channel as one ZIP (T-1004), listed as `name` until the server says what it is called. */
export async function downloadZip(zip: FilesZip, name: string): Promise<void> {
  await save({ fileId: "", name, zip }, async () => {
    const made = await filesZipUrl(zip);
    return { url: made.url, name: made.name ?? name };
  });
}

/** The same download once more. */
export const downloadAgain = (entry: DownloadEntry) => entry.zip ? downloadZip(entry.zip, entry.name) : downloadFile(entry.fileId, entry.name);

async function save(what: Pick<DownloadEntry, "fileId" | "name" | "zip">, fetched: () => Promise<{ url: string; name: string }>): Promise<void> {
  const id = crypto.randomUUID();
  useDownloads.setState((state) => ({ entries: [{ id, ...what, startedAt: Date.now(), state: "downloading" as const }, ...state.entries].slice(0, MAX_DOWNLOADS) }));
  try {
    const { url, name } = await fetched();
    const link = document.createElement("a");
    link.href = url;
    link.download = name;
    link.click();
    window.setTimeout(() => URL.revokeObjectURL(url), 60_000);
    update(id, { state: "done", name });
  } catch (error) {
    update(id, { state: "failed" });
    throw error;
  }
}
