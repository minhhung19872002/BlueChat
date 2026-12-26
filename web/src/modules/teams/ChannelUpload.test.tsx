import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { App as AntApp } from "antd";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { chosenFiles, clashesOf, droppedFiles, MAX_UPLOAD_FILES, numbered, TooManyFiles } from "../../api/channelUpload";
import { ApiError } from "../../api/errors";

const { api, uploadFile } = vi.hoisted(() => ({ uploadFile: vi.fn(), api: { channelFiles: vi.fn(), channelFolders: vi.fn(), addChannelFile: vi.fn(), addFileVersion: vi.fn(), createChannelFolder: vi.fn() } }));
vi.mock("../../api/client", () => ({ api }));
vi.mock("../../api/tus", () => ({ uploadFile }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string, values?: { count?: number; name?: string; done?: number; total?: number }) =>
  values?.count !== undefined ? `${key}:${values.count}` : values?.name ? `${key}:${values.name}` : values?.total !== undefined ? `${key}:${values.done}/${values.total}` : key }) }));
import { ChannelUpload } from "./ChannelUpload";

const place = { teamId: "t1", channelId: "c1" };
const tree = (folder: string | null, disabled: boolean) => <QueryClientProvider client={new QueryClient()}><AntApp>
  <ChannelUpload place={place} folder={folder} disabled={disabled}><p>the list</p></ChannelUpload></AntApp></QueryClientProvider>;
const show = (folder: string | null = null, disabled = false) => render(tree(folder, disabled));
const file = (name: string, text = "x") => new File([text], name, { type: "text/plain" });
const inFolder = (path: string) => Object.defineProperty(file(path.split("/").at(-1)!), "webkitRelativePath", { value: path });
const choose = (files: File[]) => fireEvent.change(document.querySelector('input[type="file"]')!, { target: { files } });
const click = async (name: string) => fireEvent.click(await screen.findByRole("button", { name }));
const results = () => screen.getAllByRole("listitem").map((item) => item.textContent);
const added = () => api.addChannelFile.mock.calls.map((call) => [call[2], call[3]]);

// A dropped folder, as the browser hands it over: its reader gives two entries at a time.
type Tree = File | { name: string; content: Tree[] };
const entryOf = (item: Tree): object => item instanceof File ? { isFile: true, isDirectory: false, name: item.name, file: (ok: (file: File) => void) => ok(item) }
  : { isFile: false, isDirectory: true, name: item.name, createReader: () => { const left = item.content.map(entryOf); return { readEntries: (ok: (part: object[]) => void) => ok(left.splice(0, 2)) }; } };
const transfer = (items: Tree[]) => ({ types: ["Files"], dropEffect: "none", items: items.map((item) => ({ kind: "file", webkitGetAsEntry: () => entryOf(item), getAsFile: () => item instanceof File ? item : null })) });

describe("putting several files and folders into a channel's Files tab (T-1002)", () => {
  beforeEach(() => {
    vi.resetAllMocks();
    uploadFile.mockImplementation((_place: unknown, sent: File) => Promise.resolve(`id:${sent.name}`));
    api.channelFiles.mockResolvedValue([{ fileId: "old", name: "Plan.txt", messageId: null }, { fileId: "posted", name: "Posted.txt", messageId: "m1" }]);
    api.channelFolders.mockResolvedValue([{ id: "a", name: "Plans", parentId: null }, { id: "b", name: "Inner", parentId: "a" }]);
    api.addChannelFile.mockResolvedValue({});
    api.addFileVersion.mockResolvedValue({});
    api.createChannelFolder.mockImplementation((_team: string, _channel: string, name: string) => Promise.resolve({ id: `folder:${name}` }));
  });
  afterEach(cleanup);

  it("sends one file after another to the open folder, and gives each its result", async () => {
    uploadFile.mockImplementation((_place: unknown, sent: File) => sent.name === "big.bin" ? Promise.reject(new ApiError(413, "file_too_large", "Too large.")) : Promise.resolve(`id:${sent.name}`));
    api.channelFiles.mockResolvedValue([]);
    show("a");
    choose([file("one.txt"), file("big.bin"), file("two.txt")]);
    expect(await screen.findByText("files.uploadDone:2 files.uploadNot:1")).toBeTruthy();
    expect(results()).toEqual(["big.bin Too large.", "one.txt files.uploadOne", "two.txt files.uploadOne"]);
    expect(api.channelFiles).toHaveBeenCalledWith("t1", "c1", "a");
    expect(added()).toEqual([["id:one.txt", "a"], ["id:two.txt", "a"]]);
    // Only what failed goes again.
    uploadFile.mockClear().mockResolvedValue("again");
    await click("files.uploadRetry");
    await waitFor(() => expect(added()).toHaveLength(3));
    expect(uploadFile).toHaveBeenCalledTimes(1);
    await waitFor(() => expect(screen.queryByRole("list")).toBeNull());
  });

  it("asks once why protected files go in all the same, without sending them again (BUG-343)", async () => {
    api.channelFiles.mockResolvedValue([]);
    api.addChannelFile.mockImplementation((_team: string, _channel: string, id: string, _folder: string | null, reason?: string) => id.startsWith("id:secret") && !reason
      ? Promise.reject(new ApiError(422, "file_dlp_override_needed", "Give a reason.")) : Promise.resolve({}));
    const prompt = vi.spyOn(window, "prompt").mockReturnValueOnce("the client asked").mockReturnValueOnce(null);
    show();
    choose([file("secret1.txt"), file("open.txt"), file("secret2.txt")]);
    expect(await screen.findByText("files.uploadDone:3")).toBeTruthy();
    expect(prompt.mock.calls).toEqual([["files.dlpReason:2"]]);
    expect(api.addChannelFile.mock.calls.map((call) => [call[2], call[4]])).toEqual([["id:secret1.txt", undefined], ["id:open.txt", undefined], ["id:secret2.txt", undefined],
      ["id:secret1.txt", "the client asked"], ["id:secret2.txt", "the client asked"]]);
    expect(uploadFile).toHaveBeenCalledTimes(3);
    choose([file("secret3.txt")]);
    expect(await screen.findByText("Give a reason.")).toBeTruthy();
    prompt.mockRestore();
  });

  it("says when a single file failed, and leaves nothing behind once it is up (T-083)", async () => {
    uploadFile.mockRejectedValueOnce(new Error("offline"));
    show();
    choose([file("new.txt")]);
    expect(await screen.findByText("files.uploadFailed")).toBeTruthy();
    choose([file("new.txt")]);
    await waitFor(() => expect(added()).toEqual([["id:new.txt", null]]));
    await waitFor(() => expect(screen.queryByText("files.uploadFailed")).toBeNull());
  });

  it("asks about taken names before anything goes up, and never overwrites", async () => {
    show();
    choose([file("PLAN.txt"), file("Posted.txt")]);
    expect(await screen.findByText("files.uploadClash:1")).toBeTruthy();
    expect(uploadFile).not.toHaveBeenCalled();
    await click("files.transferKeepBoth");
    await waitFor(() => expect(added()).toEqual([["id:PLAN (1).txt", null], ["id:Posted.txt", null]]));
    expect(await screen.findByText("files.uploadOneAs:PLAN (1).txt")).toBeTruthy();
    choose([file("Plan.txt")]);
    await click("files.uploadNewVersion:1");
    await waitFor(() => expect(api.addFileVersion).toHaveBeenCalledWith("old", "id:Plan.txt", undefined));
    uploadFile.mockClear();
    choose([file("Plan.txt"), file("c.txt")]);
    await click("files.transferSkip");
    expect(await screen.findByText("files.uploadLeftOut")).toBeTruthy();
    expect(uploadFile.mock.calls.map((call) => (call[1] as File).name)).toEqual(["c.txt"]);
  });

  it("remakes a dropped folder with what is in it, also when it holds nothing", async () => {
    show();
    const { container } = { container: screen.getByRole("group", { name: "files.uploadArea" }) };
    fireEvent.dragOver(container, { dataTransfer: transfer([]) });
    expect(container.className).toContain("is-over");
    fireEvent.drop(container, { dataTransfer: transfer([file("top.txt"), { name: "Trip", content: [file("a.txt"), file("b.txt"), { name: "Maps", content: [file("m.txt")] }, { name: "Empty", content: [] }] }]) });
    await screen.findByText("files.uploadDone:5");
    expect(container.className).not.toContain("is-over");
    expect(api.createChannelFolder.mock.calls.map((call) => [call[2], call[3]])).toEqual([["Trip", null], ["Maps", "folder:Trip"], ["Empty", "folder:Trip"]]);
    expect(added()).toEqual([["id:top.txt", null], ["id:a.txt", "folder:Trip"], ["id:b.txt", "folder:Trip"], ["id:m.txt", "folder:Maps"]]);
  });

  it("gives a folder whose name is taken a number, and says why when it can't be made", async () => {
    show();
    choose([inFolder("plans/x.txt"), inFolder("plans/y.txt")]);
    await screen.findByText("files.uploadClash:1");
    // A folder has no versions.
    expect(screen.queryByRole("button", { name: /uploadNewVersion/ })).toBeNull();
    api.createChannelFolder.mockRejectedValueOnce(new ApiError(400, "folders_full", "No more folders."));
    await click("files.transferKeepBoth");
    await screen.findByText("files.uploadDone:0 files.uploadNot:2");
    expect(results()).toEqual(["plans / x.txt No more folders.", "plans / y.txt No more folders."]);
    await click("files.uploadRetry");
    await screen.findByText("files.uploadDone:2");
    expect(api.createChannelFolder.mock.calls.map((call) => call[2] as string)).toEqual(["plans (1)", "plans (1)"]);
    expect(uploadFile).toHaveBeenCalledTimes(2);
  });

  it("puts what failed in a folder back into the same folder when tried again", async () => {
    api.addChannelFile.mockResolvedValueOnce({}).mockRejectedValueOnce(new Error("offline"));
    show();
    choose([inFolder("New/x.txt"), inFolder("New/y.txt")]);
    await click("files.uploadRetry");
    await waitFor(() => expect(added()).toEqual([["id:x.txt", "folder:New"], ["id:y.txt", "folder:New"], ["id:y.txt", "folder:New"]]));
    expect(api.createChannelFolder).toHaveBeenCalledTimes(1);
  });

  it("can be stopped, takes nothing more meanwhile, and goes on to the folder it began in", async () => {
    uploadFile.mockImplementation((_place: unknown, sent: File, _progress: unknown, stop: AbortSignal) => sent.name === "one.txt" ? Promise.resolve("one")
      : new Promise((_resolve, reject) => stop.addEventListener("abort", () => reject(new DOMException("stopped", "AbortError")))));
    const { rerender } = show();
    choose([file("one.txt"), file("two.txt"), file("three.txt")]);
    expect(await screen.findByText("files.uploadRun:1/3")).toBeTruthy();
    rerender(tree("a", false));
    fireEvent.drop(screen.getByRole("group", { name: "files.uploadArea" }), { dataTransfer: transfer([file("late.txt")]) });
    expect((await screen.findByRole("alert")).textContent).toBe("files.uploadWait");
    await click("files.transferStop");
    expect(await screen.findByText("files.uploadDone:1 files.uploadNot:2")).toBeTruthy();
    expect(added()).toEqual([["one", null]]);
  });

  it("takes nothing in a read only channel, and refuses too many at once", async () => {
    const { unmount } = show(null, true);
    expect(document.querySelector('input[type="file"]')).toBeNull();
    fireEvent.drop(screen.getByRole("group"), { dataTransfer: transfer([file("a.txt")]) });
    expect(api.channelFiles).not.toHaveBeenCalled();
    unmount();
    show();
    choose(Array.from({ length: MAX_UPLOAD_FILES + 1 }, (_, index) => file(`${index}.txt`)));
    expect((await screen.findByRole("alert")).textContent).toBe("files.uploadTooMany");
    expect(uploadFile).not.toHaveBeenCalled();
    await expect(droppedFiles(transfer([{ name: "Big", content: Array.from({ length: MAX_UPLOAD_FILES + 1 }, (_, index) => file(`${index}`)) }]) as unknown as DataTransfer)).rejects.toBeInstanceOf(TooManyFiles);
  });

  it("numbers names as the server does, and sees two chosen files of one name", () => {
    expect(numbered("Plan.docx", new Set(["plan.docx", "plan (1).docx"]))).toBe("Plan (2).docx");
    expect(numbered("v1.2 notes", new Set(), true)).toBe("v1.2 notes (1)");
    expect(numbered(".env", new Set())).toBe(".env (1)");
    expect(numbered(`${"a".repeat(251)}.txt`, new Set())).toHaveLength(255);
    expect(clashesOf(chosenFiles([file("a.txt"), file("A.txt")]), { files: [], folders: [] })).toEqual([{ name: "A.txt", folder: false, existing: null }]);
  });
});
