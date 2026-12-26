import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { App as AntApp } from "antd";
import { useState } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { TransferOutcome } from "../../api/fileTransfer";
import type { SharedFile, Team } from "../../api/types";

const { transferFiles, channelFolders } = vi.hoisted(() => ({ transferFiles: vi.fn(), channelFolders: vi.fn() }));
const { downloadZip } = vi.hoisted(() => ({ downloadZip: vi.fn() }));
vi.mock("../../store/downloads", () => ({ downloadZip }));
vi.mock("../../api/fileTransfer", async (original) => ({ ...await original<object>(), transferFiles }));
vi.mock("../../api/client", () => ({ request: vi.fn(), ApiError: class ApiError extends Error {}, api: { channelFolders } }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string, values?: { count?: number; name?: string }) => values?.count !== undefined ? `${key}:${values.count}`
  : values?.name ? `${key}:${values.name}` : key, i18n: { language: "en" } }) }));
import { FilesPanel } from "../chat/FilesPanel";
import { ChannelFolders } from "./ChannelFolders";
import { FileTransferBar, useFilePick } from "./FileTransfer";

const folders = [{ id: "a", name: "Plans", parentId: null }, { id: "b", name: "Q1", parentId: "a" }, { id: "c", name: "Notes", parentId: null }];
const files = [{ fileId: "f1", name: "one.txt", size: 1, contentType: "text/plain", inline: false, messageId: null },
  { fileId: "f2", name: "two.txt", size: 1, contentType: "text/plain", inline: false, messageId: "m1" }] as SharedFile[];
const channel = (id: string, name: string, over = {}) => ({ id, name, type: 0, ...over });
const teams = [{ id: "t1", name: "Ops", archived: false, channels: [channel("c1", "General"), channel("c2", "Old", { archived: true }), channel("s", "Shared", { hostTeamId: "t9" })] },
  { id: "t2", name: "Sales", archived: false, channels: [channel("c3", "Deals"), channel("s", "Shared", { hostTeamId: "t9" })] },
  { id: "t3", name: "Closed", archived: true, channels: [channel("c4", "Gone")] }] as unknown as Team[];
const outcome = (over: Partial<TransferOutcome>): TransferOutcome => ({ done: 0, clashes: [], failed: [], renamed: [], stopped: false, ...over });

function Tab({ canMove = true }: { canMove?: boolean }) {
  const [folder, setFolder] = useState<string | null>(null);
  const pick = useFilePick(`c1:${folder ?? ""}`, folders.filter((entry) => entry.parentId === folder), folder ? [] : files);
  return <>
    <FileTransferBar pick={pick} from={{ teamId: "t1", channelId: "c1" }} folder={folder} teams={teams} canMove={canMove} />
    <ChannelFolders folders={folders} current={folder} onOpen={setFolder} picked={pick.ids} onPick={pick.toggleFolder} />
    <FilesPanel photos={false} loading={false} files={(folder ? [] : files).map((file) => ({ ...file, author: "", when: "" }))} picked={pick.ids} onPick={pick.toggleFile} />
  </>;
}
const show = (canMove = true) => render(<QueryClientProvider client={new QueryClient()}><AntApp><Tab canMove={canMove} /></AntApp></QueryClientProvider>);
const box = (name: string) => screen.getByRole<HTMLInputElement>("checkbox", { name });
const button = (name: string) => screen.getByRole<HTMLButtonElement>("button", { name });
const channelBox = () => screen.getByRole("combobox", { name: "files.transferChannel" });
const folderBox = () => screen.getByRole<HTMLSelectElement>("combobox", { name: "files.transferFolder" });
const ready = () => waitFor(() => expect(folderBox().disabled).toBe(false));

describe("moving and copying from a channel's Files tab (T-988)", () => {
  beforeEach(() => { transferFiles.mockReset(); channelFolders.mockReset().mockResolvedValue(folders); });
  afterEach(cleanup);

  it("chooses files and folders one by one or all, and forgets them in another folder", () => {
    show();
    expect(screen.queryByRole("button", { name: "files.moveSelected" })).toBeNull();
    fireEvent.click(box("files.pick:one.txt"));
    fireEvent.click(box("files.pick:Plans"));
    expect(screen.getByText("files.picked:2")).toBeTruthy();
    expect(box("files.pickAll").indeterminate).toBe(true);
    fireEvent.click(box("files.pickAll"));
    expect(screen.getByText("files.picked:4")).toBeTruthy();
    fireEvent.click(button("Plans"));
    expect(screen.queryByText(/files\.picked/)).toBeNull();
    fireEvent.click(button("files.top"));
    expect(box("files.pick:one.txt").checked).toBe(false);
  });

  it("downloads what is chosen as one ZIP, also from a channel that is read only, and says when it failed (T-1004)", async () => {
    downloadZip.mockRejectedValueOnce(new Error("network")).mockResolvedValueOnce(undefined);
    show(false);
    fireEvent.click(box("files.pick:two.txt"));
    fireEvent.click(box("files.pick:Plans"));
    fireEvent.click(button("files.downloadSelected"));
    expect(button("files.downloadSelected").disabled).toBe(true);
    expect((await screen.findByRole("alert")).textContent).toBe("files.downloadFailed");
    expect(downloadZip).toHaveBeenCalledWith({ teamId: "t1", channelId: "c1", fileIds: ["f2"], folderIds: ["a"] }, "General.zip");
    fireEvent.click(button("files.downloadSelected"));
    await waitFor(() => expect(button("files.downloadSelected").disabled).toBe(false));
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("offers each open channel once, a shared one through its own team, and no folder a chosen one would go into", async () => {
    transferFiles.mockResolvedValue(outcome({ done: 1 }));
    show();
    fireEvent.click(box("files.pick:Plans"));
    fireEvent.click(button("files.moveSelected"));
    expect(within(channelBox()).getAllByRole("option").map((option) => option.textContent)).toEqual(["General", "Shared", "Deals"]);
    expect(document.activeElement).toBe(channelBox());
    await ready();
    expect([...folderBox().options].map((option) => option.textContent)).toEqual(["files.top", "Notes"]);
    // Where they already are.
    expect(button("files.transferMove").disabled).toBe(true);
    fireEvent.change(channelBox(), { target: { value: "t9|s" } });
    await waitFor(() => expect(channelFolders).toHaveBeenCalledWith("t9", "s"));
    await ready();
    expect(screen.getByText("files.transferMoveReaders")).toBeTruthy();
    fireEvent.change(folderBox(), { target: { value: "b" } });
    fireEvent.click(button("files.transferMove"));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(transferFiles.mock.calls[0]![0]).toMatchObject({ from: { teamId: "t1", channelId: "c1" }, to: { teamId: "t9", channelId: "s", folderId: "b" }, copy: false, onClash: 0,
      items: [{ kind: 1, id: "a", name: "Plans" }] });
    expect(await screen.findByText("files.transferMoved:1")).toBeTruthy();
    await waitFor(() => expect(document.activeElement).toBe(box("files.pickAll")));
  });

  it("asks about names that are taken and says what stayed", async () => {
    const taken = { kind: 0, id: "f1", name: "one.txt" };
    transferFiles.mockResolvedValueOnce(outcome({ done: 1, clashes: [taken], failed: [{ name: "two.txt", message: "It stays with its post." }] }))
      .mockResolvedValueOnce(outcome({ done: 1, renamed: [{ name: "one.txt", savedAs: "one (1).txt" }] }));
    show();
    fireEvent.click(box("files.pickAll"));
    fireEvent.click(button("files.copySelected"));
    await ready();
    fireEvent.click(button("files.transferCopy"));
    fireEvent.click(await screen.findByRole("button", { name: "files.transferKeepBoth" }));
    await screen.findByRole("button", { name: "files.transferClose" });
    expect(transferFiles.mock.calls[1]![0]).toMatchObject({ onClash: 1, items: [taken] });
    expect(screen.getByText("files.transferCopied:2")).toBeTruthy();
    expect(screen.getByText("It stays with its post.")).toBeTruthy();
    expect(screen.getByText("files.transferRenamedAs:one.txt")).toBeTruthy();
    fireEvent.keyDown(screen.getByRole("dialog"), { key: "Escape" });
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  it("says before a move that a file of a post stays, and moves nothing out of a read only channel", async () => {
    show();
    fireEvent.click(box("files.pick:two.txt"));
    fireEvent.click(button("files.moveSelected"));
    expect(screen.getByText("files.transferPosted:1")).toBeTruthy();
    fireEvent.change(channelBox(), { target: { value: "t2|c3" } });
    await ready();
    expect(button("files.transferMove").disabled).toBe(true);
    fireEvent.click(button("files.transferCancel"));
    await waitFor(() => expect(document.activeElement).toBe(button("files.moveSelected")));
    expect(box("files.pick:two.txt").checked).toBe(true);
    cleanup();
    show(false);
    fireEvent.click(box("files.pick:one.txt"));
    expect(screen.queryByRole("button", { name: "files.moveSelected" })).toBeNull();
    expect(button("files.copySelected")).toBeTruthy();
  });

  it("can be stopped, and stays open until the last batch has answered", async () => {
    let settle: (value: TransferOutcome) => void = () => undefined;
    transferFiles.mockImplementation(() => new Promise((resolve) => { settle = resolve; }));
    show();
    fireEvent.click(box("files.pick:one.txt"));
    fireEvent.click(button("files.copySelected"));
    await ready();
    fireEvent.click(button("files.transferCopy"));
    fireEvent.click(await screen.findByRole("button", { name: "files.transferStop" }));
    expect((transferFiles.mock.calls[0]![0] as { stop: AbortSignal }).stop.aborted).toBe(true);
    fireEvent.keyDown(screen.getByRole("dialog"), { key: "Escape" });
    expect(screen.getByRole("dialog")).toBeTruthy();
    settle(outcome({ stopped: true }));
    expect(await screen.findByText(/files\.transferStopped/)).toBeTruthy();
  });
});
