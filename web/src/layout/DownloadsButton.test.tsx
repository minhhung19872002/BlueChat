import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

const { fileObjectUrl } = vi.hoisted(() => ({ fileObjectUrl: vi.fn() }));
const { filesZipUrl } = vi.hoisted(() => ({ filesZipUrl: vi.fn() }));
vi.mock("../api/tus", () => ({ fileObjectUrl, filesZipUrl }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(cleanup);
const { DownloadsButton } = await import("./DownloadsButton");
const { downloadFile, downloadZip, useDownloads } = await import("../store/downloads");

describe("download manager (T-323)", () => {
  it("lists downloads with their state, opens with Ctrl+Alt+D and downloads a failed one again", async () => {
    window.URL.revokeObjectURL = vi.fn();
    fileObjectUrl.mockResolvedValueOnce("blob:a").mockRejectedValueOnce(new Error("gone")).mockResolvedValueOnce("blob:b");
    render(<DownloadsButton />);
    fireEvent.keyDown(window, { key: "d", ctrlKey: true, altKey: true });
    expect(screen.getByRole("dialog", { name: "downloads.title" })).toBeTruthy();
    expect(screen.getByText("downloads.empty")).toBeTruthy();

    await act(async () => { await downloadFile("f1", "plan.pdf"); });
    await act(async () => { await downloadFile("f2", "old.zip").catch(() => undefined); });
    expect(screen.getAllByRole("listitem").map((item) => item.textContent)).toEqual([
      expect.stringContaining("old.zipdownloads.state.failed"), expect.stringContaining("plan.pdfdownloads.state.done")]);

    fireEvent.click(screen.getByRole("button", { name: "downloads.retry" }));
    await waitFor(() => expect(fileObjectUrl).toHaveBeenLastCalledWith("f2"));
    await waitFor(() => expect(useDownloads.getState().entries.map((entry) => entry.state)).toEqual(["done", "done"]));
    fireEvent.click(screen.getByRole("button", { name: "downloads.clear" }));
    expect(screen.getByText("downloads.empty")).toBeTruthy();
    fireEvent.keyDown(window, { key: "Escape" });
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  it("lists a ZIP under the server's name and makes it again (T-1004)", async () => {
    window.URL.revokeObjectURL = vi.fn();
    const zip = { teamId: "t", channelId: "c", fileIds: ["f"], folderIds: [] };
    filesZipUrl.mockRejectedValueOnce(new Error("gone")).mockResolvedValueOnce({ url: "blob:z", name: "General.zip" });
    useDownloads.setState({ entries: [], open: true });
    render(<DownloadsButton />);
    await act(async () => { await downloadZip(zip, "Files.zip").catch(() => undefined); });
    fireEvent.click(screen.getByRole("button", { name: "downloads.retry" }));
    await waitFor(() => expect(screen.getByRole("listitem").textContent).toContain("General.zipdownloads.state.done"));
    expect(filesZipUrl).toHaveBeenCalledTimes(2);
    expect(filesZipUrl).toHaveBeenLastCalledWith(zip);
    act(() => useDownloads.setState({ entries: [], open: false }));
  });

  it("keeps each person's list on the device; one cut off by leaving the page shows as failed", async () => {
    const { keepDownloadsFor } = await import("../store/downloads");
    fileObjectUrl.mockResolvedValue("blob:c");
    keepDownloadsFor("ann");
    await act(async () => { await downloadFile("f3", "notes.txt"); });
    const kept = JSON.parse(localStorage.getItem("bc.downloads.ann")!) as { name: string; state: string }[];
    expect(kept.map((entry) => [entry.name, entry.state])).toEqual([["notes.txt", "done"]]);
    localStorage.setItem("bc.downloads.ann", JSON.stringify([{ ...kept[0], state: "downloading" }]));

    keepDownloadsFor("ben");
    expect(useDownloads.getState().entries).toEqual([]);
    keepDownloadsFor("ann");
    expect(useDownloads.getState().entries.map((entry) => [entry.name, entry.state])).toEqual([["notes.txt", "failed"]]);
    keepDownloadsFor(null);
    expect(useDownloads.getState().entries).toEqual([]);
    localStorage.removeItem("bc.downloads.ann");
  });
});
