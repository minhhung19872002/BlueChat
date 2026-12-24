import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { FilesWorkspace, fileKindOf, type FileSummary } from "./FilesWorkspace";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(cleanup);

describe("files workspace", () => {
  const files: FileSummary[] = [
    { id: "a", name: "Alpha.pdf", location: "Team", sizeBytes: 1024, updatedAt: "2026-01-01T00:00:00Z" },
    { id: "b", name: "Beta.txt", location: "Chat", sizeBytes: 30, updatedAt: "2026-02-01T00:00:00Z" },
  ];

  it("shows an image's thumbnail in the grid, the icon in the list, and releases it (T-320)", async () => {
    localStorage.setItem("bc.files.layout", "grid");
    const revoke = vi.spyOn(URL, "revokeObjectURL").mockImplementation(() => undefined);
    const load = vi.fn().mockResolvedValue("blob:photo");
    const failing = vi.fn().mockRejectedValue(new Error("gone"));
    const { container, unmount } = render(<FilesWorkspace selectedId={null} files={[
      { ...files[0]!, id: "p", name: "Photo.png", thumbnail: load },
      { ...files[1]!, id: "q", name: "Broken.png", thumbnail: failing },
    ]} />);
    await waitFor(() => expect(container.querySelector("img")?.getAttribute("src")).toBe("blob:photo"));
    expect(container.querySelectorAll("img")).toHaveLength(1);
    fireEvent.click(screen.getByRole("radio", { name: "files.layoutList" }));
    expect(container.querySelector("img")).toBeNull();
    expect(revoke).toHaveBeenCalledWith("blob:photo");
    unmount();
    revoke.mockRestore();
    localStorage.removeItem("bc.files.layout");
  });

  it("narrows the list to one type of file (T-363)", () => {
    expect(fileKindOf("Báo cáo.DOCX")).toBe("documents");
    expect(fileKindOf("photo.heic")).toBe("images");
    expect(fileKindOf("noext")).toBeNull();
    render(<FilesWorkspace files={files} selectedId={null} />);
    fireEvent.change(screen.getByRole("combobox", { name: "files.kind" }), { target: { value: "pdf" } });
    expect(screen.getByText("Alpha.pdf")).toBeTruthy();
    expect(screen.queryByText("Beta.txt")).toBeNull();
    fireEvent.change(screen.getByRole("combobox", { name: "files.kind" }), { target: { value: "documents" } });
    expect(screen.getByText("Beta.txt")).toBeTruthy();
    expect(screen.queryByText("Alpha.pdf")).toBeNull();
  });

  it("switches between list and grid and keeps the choice (T-320)", () => {
    localStorage.removeItem("bc.files.layout");
    const { unmount } = render(<FilesWorkspace files={files} selectedId={null} />);
    expect(document.querySelector(".bc-files-items")!.classList.contains("is-grid")).toBe(false);
    fireEvent.click(screen.getByRole("radio", { name: "files.layoutGrid" }));
    expect(document.querySelector(".bc-files-items")!.classList.contains("is-grid")).toBe(true);
    unmount();
    render(<FilesWorkspace files={files} selectedId={null} />);
    expect(screen.getByRole("radio", { name: "files.layoutGrid" }).getAttribute("aria-checked")).toBe("true");
    localStorage.removeItem("bc.files.layout");
  });

  it("shows unavailable state without suggesting that files do not exist", () => {
    render(<FilesWorkspace files={[]} selectedId={null} unavailable />);
    expect(screen.getByRole("heading", { name: "files.unavailableTitle" })).toBeTruthy();
    expect(screen.queryByRole("textbox")).toBeNull();
  });

  it("sorts and filters authorized metadata, then selects a file", () => {
    const select = vi.fn();
    render(<FilesWorkspace files={files} selectedId={null} onSelect={select} />);
    const list = screen.getByRole("list");
    expect(within(list).getAllByRole("button")[0]?.textContent).toContain("Beta.txt");
    fireEvent.change(screen.getByRole("combobox", { name: "files.sort" }), { target: { value: "name" } });
    expect(within(list).getAllByRole("button")[0]?.textContent).toContain("Alpha.pdf");
    fireEvent.change(screen.getByRole("textbox", { name: "files.search" }), { target: { value: "beta" } });
    expect(screen.queryByText("Alpha.pdf")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: /Beta.txt/ }));
    expect(select).toHaveBeenCalledWith("b");
  });

  it("says it is loading, not that there are no files, until the server has answered (BUG-208)", () => {
    const { rerender } = render(<FilesWorkspace files={[]} selectedId={null} loading />);
    const waiting = screen.getByRole("status").textContent;
    rerender(<FilesWorkspace files={[]} selectedId={null} />);
    expect(screen.queryByRole("status")).toBeNull();
    expect(screen.queryByText(waiting!)).toBeNull();
  });
});
