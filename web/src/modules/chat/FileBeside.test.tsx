import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string, vars?: Record<string, string>) => vars?.name ? `${key}:${vars.name}` : key,
  i18n: { language: "en" } }) }));
const { blob, opened } = vi.hoisted(() => ({ blob: vi.fn(), opened: vi.fn() }));
vi.mock("../../api/tus", () => ({ fileBlob: (id: string) => blob(id), fileObjectUrl: vi.fn(), downloadFile: vi.fn() }));
vi.mock("../../api/fileOpens", () => ({ markFileOpened: (id: string) => opened(id) }));
afterEach(cleanup);
const { FileBesideContext, FileBesidePane, besideKind } = await import("./FileBeside");
const { AttachmentList } = await import("./Attachments");

describe("files beside their conversation (T-824)", () => {
  it("opens PDF, HTML and Markdown files, and nothing else", () => {
    expect(besideKind({ name: "plan.pdf", contentType: "application/pdf" })).toBe("pdf");
    expect(besideKind({ name: "page.html", contentType: "application/octet-stream" })).toBe("html");
    expect(besideKind({ name: "README.md", contentType: "text/plain" })).toBe("markdown");
    expect(besideKind({ name: "sheet.xlsx", contentType: "application/vnd.ms-excel" })).toBeNull();
  });

  it("offers the button only inside a conversation", () => {
    const files = [{ fileId: "f1", name: "notes.md", size: 10, contentType: "text/markdown", inline: false },
      { fileId: "f2", name: "data.zip", size: 10, contentType: "application/zip", inline: false }];
    const { rerender } = render(<AttachmentList attachments={files} />);
    expect(screen.queryByRole("button", { name: "files.beside.open:notes.md" })).toBeNull();
    const open = vi.fn();
    rerender(<FileBesideContext.Provider value={open}><AttachmentList attachments={files} /></FileBesideContext.Provider>);
    expect(screen.queryByRole("button", { name: "files.beside.open:data.zip" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "files.beside.open:notes.md" }));
    expect(open).toHaveBeenCalledWith(expect.objectContaining({ fileId: "f1", name: "notes.md" }));
  });

  it("shows Markdown formatted or as written (T-928) and HTML in a sandbox without scripts, and closes", async () => {
    blob.mockResolvedValue(new Blob(["# Plan\n- step"], { type: "application/octet-stream" }));
    const onClose = vi.fn();
    const { rerender } = render(<FileBesidePane file={{ fileId: "f1", name: "plan.md", contentType: "text/markdown" }} onClose={onClose} />);
    expect(await screen.findByRole("heading", { name: "Plan" })).toBeTruthy();
    fireEvent.click(screen.getByRole("checkbox", { name: "files.markdownSource" }));
    expect(screen.getByText(/# Plan/)).toBeTruthy();
    expect(opened).toHaveBeenCalledWith("f1");
    Object.assign(URL, { createObjectURL: vi.fn(() => "blob:page"), revokeObjectURL: vi.fn() });
    blob.mockResolvedValue(new Blob(["<p>hi</p><script>alert(1)</script>"]));
    rerender(<FileBesidePane key="f2" file={{ fileId: "f2", name: "page.html", contentType: "text/html" }} onClose={onClose} />);
    const frame = await screen.findByTitle("files.beside.frame:page.html");
    expect(frame.getAttribute("sandbox")).toBe("");
    expect(frame.getAttribute("src")).toBe("blob:page");
    fireEvent.click(screen.getByRole("button", { name: "files.beside.close" }));
    expect(onClose).toHaveBeenCalled();
  });
});
