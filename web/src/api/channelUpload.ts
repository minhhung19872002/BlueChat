import { api } from "./client";
import { dlpReasonOf, needsDlpReason } from "./dlp";
import { ApiError } from "./errors";
import type { ChannelPlace } from "./fileTransfer";
import { uploadFile } from "./tus";

// Several files, and whole folders, put into a channel's Files tab in one go (T-1002). Each file goes up as a single one always did
// (tus, then into the tab), so the size, type and rights rules are the server's own.

/** One file to put in, with the folders it came in ("Plans", "Q1"); none for a file chosen on its own. */
export interface UploadEntry { file: File; folders: string[] }
/** What was chosen or dropped. `empty`: folders without a file in them, which are made all the same. */
export interface UploadChoice { entries: UploadEntry[]; empty: string[][] }

/** Most files in one go; more is refused with a word about it rather than cut off. */
export const MAX_UPLOAD_FILES = 1000;

export class TooManyFiles extends Error {}

/** Files from the picker. A folder picker gives each file its path. */
export function chosenFiles(files: Iterable<File>): UploadChoice {
  return { empty: [], entries: [...files].map((file) => ({ file, folders: (file.webkitRelativePath || "").split("/").slice(0, -1) })) };
}

/** What was dropped, with the content of dropped folders. Must be called while the drop is handled: the browser empties it afterwards. */
export function droppedFiles(data: DataTransfer): Promise<UploadChoice> {
  const roots = [...data.items].filter((item) => item.kind === "file").map((item) => ({ entry: item.webkitGetAsEntry?.() ?? null, file: item.getAsFile() }));
  return (async () => {
    const choice: UploadChoice = { entries: [], empty: [] };
    const take = (file: File, folders: string[]) => {
      if (choice.entries.length >= MAX_UPLOAD_FILES) throw new TooManyFiles();
      choice.entries.push({ file, folders });
    };
    const walk = async (entry: FileSystemEntry, folders: string[]): Promise<void> => {
      if (entry.isFile) {
        take(await new Promise<File>((resolve, reject) => (entry as FileSystemFileEntry).file(resolve, reject)), folders);
        return;
      }
      const here = [...folders, entry.name];
      const reader = (entry as FileSystemDirectoryEntry).createReader();
      let any = false;
      // A reader gives a part at a time, and nothing at the end.
      for (;;) {
        const part = await new Promise<FileSystemEntry[]>((resolve, reject) => reader.readEntries(resolve, reject));
        if (part.length === 0) break;
        any = true;
        for (const child of part) await walk(child, here);
      }
      if (!any) choice.empty.push(here);
    };
    for (const { entry, file } of roots) {
      if (entry?.isDirectory) await walk(entry, []);
      else if (file) take(file, []);
    }
    return choice;
  })();
}

/** "Plan.docx" → "Plan (1).docx": the first number that `taken` (lower case) lacks, as the server numbers a moved file (T-988). */
export function numbered(name: string, taken: ReadonlySet<string>, folder = false, max = folder ? 100 : 255): string {
  const dot = folder ? -1 : name.lastIndexOf(".");
  const extension = dot > 0 && name.length - dot <= 20 ? name.slice(dot) : "";
  const stem = name.slice(0, name.length - extension.length);
  for (let number = 1; ; number++) {
    const suffix = ` (${number})${extension}`;
    const candidate = stem.slice(0, max - suffix.length).trimEnd() + suffix;
    if (!taken.has(candidate.toLowerCase())) return candidate;
  }
}

/** One thing at the top of what was chosen: a file, or a folder with all it holds. */
export interface UploadTop { name: string; folder: boolean; /** The file already in the tab with this name, which it can become a new version of. */ existing: string | null }
export const ClashAnswer = { KeepBoth: 0, NewVersion: 1, LeaveOut: 2 } as const;

export interface TabContent { files: { fileId: string; name: string }[]; folders: { name: string }[] }

/** The names that are taken in the folder the choice goes to. Two chosen files of one name clash with each other too. */
export function clashesOf(choice: UploadChoice, tab: TabContent): UploadTop[] {
  const files = new Map(tab.files.map((file) => [file.name.toLowerCase(), file.fileId]));
  const folders = new Set(tab.folders.map((folder) => folder.name.toLowerCase()));
  const clashes: UploadTop[] = [];
  const seen = new Set<string>();
  for (const { file, folders: path } of choice.entries) {
    if (path.length > 0) continue;
    const key = file.name.toLowerCase();
    if (files.has(key) || seen.has(key)) clashes.push({ name: file.name, folder: false, existing: files.get(key) ?? null });
    seen.add(key);
  }
  for (const name of new Set([...choice.entries.map((entry) => entry.folders), ...choice.empty].filter((path) => path.length > 0).map((path) => path[0]!))) {
    if (folders.has(name.toLowerCase())) clashes.push({ name, folder: true, existing: null });
  }
  return clashes;
}

export const UploadState = { Waiting: 0, Sending: 1, Done: 2, Failed: 3, Stopped: 4, LeftOut: 5 } as const;
export interface UploadRow { path: string; state: number; percent: number; message: string | null; savedAs: string | null; newVersion: boolean }

export type MadeFolders = Map<string, Promise<{ id: string } | null>>;

/**
 * Puts the choice into the folder `into`, one file after another; one that fails doesn't stop the rest. Nothing already in the tab is
 * ever replaced: a taken name gets a number, becomes a new version (the content it had stays in the version history), or is left out.
 * Files a DLP policy lets through with a reason (BUG-343) are put in last, all with one question: `askReason` gets their names.
 */
export async function uploadAll({ place, into, choice, tab, answer, fallback, onRows, onStored, stop, askReason, made = new Map() }: {
  place: ChannelPlace; into: string | null; choice: UploadChoice; tab: TabContent; answer: number; fallback: string;
  onRows: (rows: UploadRow[]) => void; onStored?: () => void; stop: AbortSignal; askReason?: (names: string[]) => string | null;
  /** The folders made so far: given again with what failed, so its files join the others. */
  made?: MadeFolders }): Promise<{ rows: UploadRow[]; failed: UploadChoice }> {
  const taken = new Set(tab.files.map((file) => file.name.toLowerCase()));
  const existing = new Map(tab.files.map((file) => [file.name.toLowerCase(), file.fileId]));
  const takenFolders = new Set(tab.folders.map((folder) => folder.name.toLowerCase()));
  let rows: UploadRow[] = [...choice.entries.map(({ file, folders }) => [...folders, file.name].join(" / ")), ...choice.empty.map((path) => path.join(" / "))]
    .map((path) => ({ path, state: UploadState.Waiting, percent: 0, message: null, savedAs: null, newVersion: false }));
  const set = (index: number, change: Partial<UploadRow>) => {
    rows = rows.map((row, at) => at === index ? { ...row, ...change } : row);
    onRows(rows);
  };
  const failed: UploadChoice = { entries: [], empty: [] };
  const reason = (error: unknown) => error instanceof ApiError && error.message ? error.message : fallback;

  // Folders are made once, when the first thing in them comes; what fails there fails for all in it. Null: left out with its content.
  const refused: string[] = [];
  const folderOf = (path: string[]): Promise<{ id: string | null } | null> => {
    if (path.length === 0) return Promise.resolve({ id: into });
    const key = JSON.stringify(path);
    let making = made.get(key);
    if (!making) {
      making = (async () => {
        const parent = await folderOf(path.slice(0, -1));
        if (!parent) return null;
        const name = path[path.length - 1]!;
        let called = name;
        if (path.length === 1 && takenFolders.has(name.toLowerCase())) {
          if (answer === ClashAnswer.LeaveOut) return null;
          called = numbered(name, takenFolders, true);
        }
        if (path.length === 1) takenFolders.add(called.toLowerCase());
        const folder = await api.createChannelFolder(place.teamId, place.channelId, called, parent.id);
        onStored?.();
        return { id: folder.id };
      })();
      made.set(key, making);
      making.catch(() => refused.push(key));
    }
    return making;
  };

  // Already up, and waiting for a reason.
  const waiting: { index: number; entry: UploadEntry; name: string; message: string; store: (reason?: string) => Promise<void> }[] = [];
  const fail = (index: number, entry: UploadEntry, message: string) => {
    failed.entries.push(entry);
    set(index, { state: UploadState.Failed, message });
  };
  onRows(rows);
  for (const [index, { file, folders }] of choice.entries.entries()) {
    if (stop.aborted) break;
    try {
      const target = await folderOf(folders);
      const key = file.name.toLowerCase();
      const clash = folders.length === 0 && taken.has(key);
      if (!target || (clash && answer === ClashAnswer.LeaveOut)) {
        set(index, { state: UploadState.LeftOut });
        continue;
      }
      const version = clash && answer === ClashAnswer.NewVersion ? existing.get(key) : undefined;
      const name = clash && !version ? numbered(file.name, taken) : file.name;
      set(index, { state: UploadState.Sending });
      const sent = name === file.name ? file : new File([file], name, { type: file.type, lastModified: file.lastModified });
      const id = await uploadFile(place, sent, ({ sent: bytes, total }) => set(index, { percent: total > 0 ? Math.floor((bytes / total) * 100) : 100 }), stop);
      const store = async (reason?: string) => {
        if (version) await api.addFileVersion(version, id, reason);
        else await api.addChannelFile(place.teamId, place.channelId, id, target.id, reason);
        if (folders.length === 0) taken.add(name.toLowerCase());
        set(index, { state: UploadState.Done, percent: 100, savedAs: name === file.name ? null : name, newVersion: version !== undefined });
        onStored?.();
      };
      try {
        await store();
      } catch (error) {
        if (!askReason || !needsDlpReason(error)) throw error;
        if (folders.length === 0) taken.add(name.toLowerCase());
        waiting.push({ index, entry: { file, folders }, name: file.name, message: reason(error), store });
        set(index, { state: UploadState.Waiting });
      }
    } catch (error) {
      if (stop.aborted) break;
      fail(index, { file, folders }, reason(error));
    }
  }
  if (waiting.length > 0 && !stop.aborted) {
    const given = dlpReasonOf(askReason?.(waiting.map((item) => item.name)));
    for (const item of waiting) {
      if (stop.aborted) break;
      if (!given) {
        fail(item.index, item.entry, item.message);
        continue;
      }
      try {
        await item.store(given);
      } catch (error) {
        fail(item.index, item.entry, reason(error));
      }
    }
  }
  for (const [at, path] of choice.empty.entries()) {
    if (stop.aborted) break;
    const index = choice.entries.length + at;
    try {
      set(index, { state: await folderOf(path) ? UploadState.Done : UploadState.LeftOut, percent: 100 });
    } catch (error) {
      failed.empty.push(path);
      set(index, { state: UploadState.Failed, message: reason(error) });
    }
  }
  for (const key of refused) made.delete(key);
  rows = rows.map((row) => row.state === UploadState.Waiting || row.state === UploadState.Sending ? { ...row, state: UploadState.Stopped } : row);
  onRows(rows);
  return { rows, failed };
}
