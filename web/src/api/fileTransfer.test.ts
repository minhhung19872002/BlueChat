import { beforeEach, describe, expect, it, vi } from "vitest";
import { ApiError } from "./errors";

const { request } = vi.hoisted(() => ({ request: vi.fn() }));
vi.mock("./client", () => ({ request }));
import { NameClash, TransferKind, TransferStatus, transferFiles, type TransferProgress } from "./fileTransfer";

interface Sent { items: { kind: number; id: string; folderId?: string }[]; onClash: number; copy: boolean; targetFolderId: string | null }
const from = { teamId: "t1", channelId: "c1" };
const to = { teamId: "t2", channelId: "c2", folderId: "f9" };
const files = (count: number) => Array.from({ length: count }, (_, index) => ({ kind: TransferKind.File, id: `f${index}`, name: `${index}.txt` }));
const done = (item: { kind: number; id: string }) => ({ ...item, status: TransferStatus.Done as number, name: null, savedAs: null, code: null, message: null });
const transfers = () => request.mock.calls.filter((call) => call[1] === "/api/v1/files/transfer").map((call) => call[2] as Sent);

describe("moving and copying files (T-988)", () => {
  beforeEach(() => { request.mockReset(); });

  it("goes in batches, sends again what the server had no time for, and reports each refusal", async () => {
    let first = true;
    request.mockImplementation((_method: string, _path: string, body: Sent) => {
      const items = body.items.map((item, index) => first && index > 20 ? { ...done(item), status: TransferStatus.Pending }
        : item.id === "f3" ? { ...done(item), status: TransferStatus.Failed, message: "It stays." }
        : item.id === "f4" ? { ...done(item), status: TransferStatus.Conflict } : item.id === "f5" ? { ...done(item), savedAs: "5 (1).txt" } : done(item));
      first = false;
      return Promise.resolve({ items, next: [], leftFolders: [] });
    });
    const seen: TransferProgress[] = [];
    const outcome = await transferFiles({ from, to, copy: false, onClash: NameClash.Ask, items: files(60), fallback: "no", onProgress: (progress) => seen.push(progress) });
    expect(transfers().map((sent) => sent.items.length)).toEqual([25, 25, 14]);
    expect(transfers()[1]!.items[0]!.id).toBe("f21");
    expect(outcome).toMatchObject({ done: 58, failed: [{ name: "3.txt", message: "It stays." }], clashes: [{ id: "f4", name: "4.txt" }],
      renamed: [{ name: "5.txt", savedAs: "5 (1).txt" }], stopped: false });
    expect(seen.at(-1)).toEqual({ done: 60, total: 60 });
  });

  it("sends a folder's files after it to the folder made for them, then clears the emptied folders", async () => {
    request.mockImplementation((_method: string, path: string, body: Sent) => Promise.resolve(path.endsWith("empty-folders") ? { removed: 2 }
      : { items: body.items.map(done), next: body.items[0]!.kind === TransferKind.Folder ? [{ fileId: "x", folderId: "new", name: "x.txt" }] : [],
        leftFolders: body.items[0]!.kind === TransferKind.Folder ? ["d1", "d2"] : [] }));
    const outcome = await transferFiles({ from, to, copy: false, onClash: NameClash.Ask, items: [{ kind: TransferKind.Folder, id: "d1", name: "Plans" }], fallback: "no" });
    expect(outcome.done).toBe(2);
    expect(transfers()[1]).toMatchObject({ onClash: NameClash.KeepBoth, items: [{ kind: TransferKind.File, id: "x", folderId: "new" }] });
    expect(request).toHaveBeenLastCalledWith("POST", "/api/v1/files/transfer/empty-folders", { ...from, folderIds: ["d1", "d2"] });
  });

  it("goes on after a batch that failed, and stops when asked", async () => {
    request.mockRejectedValueOnce(new ApiError(403, "barrier_blocked", "You can't reach them."))
      .mockImplementation((_method: string, _path: string, body: Sent) => Promise.resolve({ items: body.items.map(done), next: [], leftFolders: [] }));
    const outcome = await transferFiles({ from, to, copy: true, onClash: NameClash.Ask, items: files(30), fallback: "no" });
    expect(outcome.done).toBe(5);
    expect(outcome.failed).toHaveLength(25);
    expect(outcome.failed[0]!.message).toBe("You can't reach them.");
    const stop = new AbortController();
    const stopped = await transferFiles({ from, to, copy: true, onClash: NameClash.Ask, items: files(60), fallback: "no", stop: stop.signal,
      onProgress: (progress) => { if (progress.done > 0) stop.abort(); } });
    expect(stopped).toMatchObject({ done: 25, stopped: true });
  });
});
