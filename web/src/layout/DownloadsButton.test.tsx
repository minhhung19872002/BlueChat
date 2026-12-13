import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

const { fileObjectUrl } = vi.hoisted(() => ({ fileObjectUrl: vi.fn() }));
vi.mock("../api/tus", () => ({ fileObjectUrl }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(cleanup);
const { DownloadsButton } = await import("./DownloadsButton");
const { downloadFile, useDownloads } = await import("../store/downloads");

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
});
