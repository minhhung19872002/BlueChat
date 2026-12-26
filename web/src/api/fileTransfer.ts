import { request } from "./client";
import { FILE_REASON_NEEDED, dlpReasonOf } from "./dlp";
import { ApiError } from "./errors";

// Moving and copying files and folders of a channel's Files tab (T-988). The server takes a batch at a time and says what became of each
// item; the files of a folder follow as items of their own, so nothing here grows into one long request.

export const TransferKind = { File: 0, Folder: 1 } as const;
export const NameClash = { Ask: 0, KeepBoth: 1 } as const;
export const TransferStatus = { Done: 0, Conflict: 1, Failed: 2, Pending: 3 } as const;

/** One file or folder chosen in the tab. */
export interface TransferChoice { kind: number; id: string; name: string }

export interface ChannelPlace { teamId: string; channelId: string }

export interface TransferTarget extends ChannelPlace { folderId: string | null }

interface TransferEntry extends TransferChoice { folderId?: string | null }

interface TransferAnswer {
  items: { kind: number; id: string; status: number; name: string | null; savedAs: string | null; code: string | null; message: string | null }[];
  next: { fileId: string; folderId: string; name: string }[];
  leftFolders: string[];
}

export interface TransferProgress { done: number; total: number }

export interface TransferOutcome {
  /** Files and folders that arrived, files inside folders included. */
  done: number;
  /** Those whose name is taken at the destination: still where they were. */
  clashes: TransferChoice[];
  failed: { name: string; message: string }[];
  /** Given another name because theirs was taken. */
  renamed: { name: string; savedAs: string }[];
  /** Stopped by the person before the end. */
  stopped: boolean;
}

const BATCH = 25;
const FOLDERS = 500;

export const fileTransferApi = {
  send: (from: ChannelPlace, to: TransferTarget, copy: boolean, onClash: number, items: TransferEntry[], dlpOverrideReason?: string) =>
    request<TransferAnswer>("POST", "/api/v1/files/transfer", {
      ...from, targetTeamId: to.teamId, targetChannelId: to.channelId, targetFolderId: to.folderId, copy, onClash, dlpOverrideReason,
      items: items.map(({ kind, id, folderId }) => ({ kind, id, folderId })),
    }),
  removeEmptyFolders: (from: ChannelPlace, folderIds: string[]) =>
    request<{ removed: number }>("POST", "/api/v1/files/transfer/empty-folders", { ...from, folderIds }),
};

/** Runs the whole transfer, batch after batch. A batch that fails is told for each of its items and the rest still goes. Files a DLP policy
 * lets through with a reason (BUG-343) come last, all with one question: `askReason` gets their names. */
export async function transferFiles(options: { from: ChannelPlace; to: TransferTarget; copy: boolean; onClash: number; items: TransferChoice[];
  onProgress?: (progress: TransferProgress) => void; stop?: AbortSignal; fallback: string; askReason?: (names: string[]) => string | null }): Promise<TransferOutcome> {
  const { from, to, copy, items, onProgress, stop, fallback, askReason } = options;
  const outcome: TransferOutcome = { done: 0, clashes: [], failed: [], renamed: [], stopped: false };
  let total = items.length;
  let settled = 0;
  const left = new Set<string>();
  const inside: TransferEntry[] = [];
  const protectedItems: { entry: TransferEntry; onClash: number; message: string }[] = [];
  const run = async (queue: TransferEntry[], onClash: number, reason?: string) => {
    while (queue.length > 0) {
      if (stop?.aborted) {
        outcome.stopped = true;
        return;
      }
      const batch = queue.splice(0, BATCH);
      let answer: TransferAnswer;
      try {
        answer = await fileTransferApi.send(from, to, copy, onClash, batch, reason);
      } catch (error) {
        const message = error instanceof ApiError && error.title ? error.title : fallback;
        outcome.failed.push(...batch.map((item) => ({ name: item.name, message })));
        settled += batch.length;
        onProgress?.({ done: settled, total });
        continue;
      }
      const later: TransferEntry[] = [];
      answer.items.forEach((item, index) => {
        const sent = batch[index]!;
        if (item.status === TransferStatus.Pending) {
          later.push(sent);
          return;
        }
        if (item.code === FILE_REASON_NEEDED && askReason && !reason) {
          protectedItems.push({ entry: sent, onClash, message: item.message ?? fallback });
          return;
        }
        settled++;
        if (item.status === TransferStatus.Done) {
          outcome.done++;
          if (item.savedAs) outcome.renamed.push({ name: sent.name, savedAs: item.savedAs });
        } else if (item.status === TransferStatus.Conflict) outcome.clashes.push({ kind: sent.kind, id: sent.id, name: sent.name });
        else outcome.failed.push({ name: sent.name, message: item.message ?? fallback });
      });
      queue.unshift(...later);
      answer.leftFolders.forEach((id) => left.add(id));
      inside.push(...answer.next.map((file) => ({ kind: TransferKind.File, id: file.fileId, name: file.name, folderId: file.folderId })));
      total += answer.next.length;
      onProgress?.({ done: settled, total });
    }
  };
  onProgress?.({ done: 0, total });
  await run([...items], options.onClash);
  // The folders just made are new, so two files of one name there both came from the same folder: both are kept.
  await run(inside, NameClash.KeepBoth);
  if (protectedItems.length > 0 && !outcome.stopped) {
    const reason = dlpReasonOf(askReason?.(protectedItems.map((item) => item.entry.name)));
    if (reason) {
      for (const onClash of new Set(protectedItems.map((item) => item.onClash))) {
        await run(protectedItems.filter((item) => item.onClash === onClash).map((item) => item.entry), onClash, reason);
      }
    } else outcome.failed.push(...protectedItems.map((item) => ({ name: item.entry.name, message: item.message })));
  }
  // Folders that moved to another channel go from here once empty; one that still holds something stays.
  const emptied = [...left];
  for (let at = 0; at < emptied.length; at += FOLDERS) {
    await fileTransferApi.removeEmptyFolders(from, emptied.slice(at, at + FOLDERS)).catch(() => undefined);
  }
  return outcome;
}
