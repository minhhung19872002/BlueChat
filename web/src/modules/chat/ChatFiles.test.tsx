import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { downloadZip } from "../../store/downloads";
import { ChatFiles } from "./ChatFiles";

vi.mock("../../store/downloads", () => ({ downloadZip: vi.fn(() => Promise.resolve()), downloadFile: vi.fn() }));
vi.mock("../../api/tus", () => ({ fileObjectUrl: vi.fn(() => new Promise(() => undefined)) }));
vi.mock("../../api/client", () => ({ ApiError: class ApiError extends Error {} }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const file = (fileId: string) => ({ fileId, name: `${fileId}.pdf`, size: 2048, contentType: "application/pdf", inline: false, author: "Ann", when: "today" });
const boxes = () => screen.getAllByRole("checkbox") as HTMLInputElement[];

describe("a chat's files as one ZIP (T-1004)", () => {
  it("downloads the chosen files, named after the chat; a file sent twice counts once", async () => {
    render(<ChatFiles chatName="Budget" photos={false} loading={false} files={[file("a"), file("b"), file("a")]} />);
    expect(screen.queryByRole("button", { name: "files.downloadSelected" })).toBeNull();
    fireEvent.click(boxes()[1]!);
    expect(boxes()[3]!.checked).toBe(true);
    fireEvent.click(screen.getByRole("button", { name: "files.downloadSelected" }));
    expect(downloadZip).toHaveBeenLastCalledWith({ teamId: null, channelId: null, fileIds: ["a"], folderIds: [] }, "Budget.zip");
    await waitFor(() => expect(screen.queryByText("files.downloading")).toBeNull());
    fireEvent.click(boxes()[0]!);
    fireEvent.click(screen.getByRole("button", { name: "files.downloadSelected" }));
    expect(downloadZip).toHaveBeenLastCalledWith(expect.objectContaining({ fileIds: ["a", "b"] }), "Budget.zip");
    await waitFor(() => expect(screen.queryByText("files.downloading")).toBeNull());
  });

  it("says when it failed, offers nothing to choose for one file, and takes at most 100", async () => {
    vi.mocked(downloadZip).mockRejectedValueOnce(new Error("offline"));
    const { rerender } = render(<ChatFiles chatName="" photos={false} loading={false} files={[file("a"), file("b")]} />);
    fireEvent.click(boxes()[0]!);
    fireEvent.click(screen.getByRole("button", { name: "files.downloadSelected" }));
    expect((await screen.findByRole("alert")).textContent).toBe("files.downloadFailed");
    rerender(<ChatFiles chatName="" photos={false} loading={false} files={[file("a")]} />);
    expect(screen.queryByRole("checkbox")).toBeNull();
    cleanup();
    render(<ChatFiles chatName="" photos={false} loading={false} files={Array.from({ length: 101 }, (_, i) => file(`f${i}`))} />);
    fireEvent.click(boxes()[0]!);
    expect(screen.getByRole("button", { name: "files.downloadSelected" })).toHaveProperty("disabled", true);
    expect(screen.getByRole("alert").textContent).toBe("files.pickAtMost");
  });
});
