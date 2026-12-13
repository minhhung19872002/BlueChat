import { create } from "zustand";
import { fileObjectUrl } from "../api/tus";

/**
 * The files this session downloaded (T-323; Microsoft Support "What's new in Microsoft Teams", June 2026, read 2026-12-13: the download
 * manager in the title bar, or by a keyboard shortcut, lets you follow downloads while working). Kept for the page's life only; the
 * bytes are fetched with the person's session and handed to the browser, which saves them.
 */
export interface DownloadEntry { id: string; fileId: string; name: string; startedAt: number; state: "downloading" | "done" | "failed" }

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

const update = (id: string, change: Partial<DownloadEntry>) =>
  useDownloads.setState((state) => ({ entries: state.entries.map((entry) => entry.id === id ? { ...entry, ...change } : entry) }));

/** Fetches a file and has the browser save it, listing it in the download manager; rejects when the file could not be fetched. */
export async function downloadFile(fileId: string, name: string): Promise<void> {
  const id = crypto.randomUUID();
  useDownloads.setState((state) => ({ entries: [{ id, fileId, name, startedAt: Date.now(), state: "downloading" as const }, ...state.entries].slice(0, MAX_DOWNLOADS) }));
  try {
    const url = await fileObjectUrl(fileId);
    const link = document.createElement("a");
    link.href = url;
    link.download = name;
    link.click();
    window.setTimeout(() => URL.revokeObjectURL(url), 60_000);
    update(id, { state: "done" });
  } catch (error) {
    update(id, { state: "failed" });
    throw error;
  }
}
