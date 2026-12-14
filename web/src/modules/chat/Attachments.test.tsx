import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { AttachmentList } from "./Attachments";

const { fileObjectUrl, fileBlob } = vi.hoisted(() => ({ fileObjectUrl: vi.fn(), fileBlob: vi.fn() }));
vi.mock("../../api/tus", () => ({ fileObjectUrl, fileBlob }));
const { downloadFile } = vi.hoisted(() => ({ downloadFile: vi.fn() }));
vi.mock("../../store/downloads", () => ({ downloadFile }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });
URL.revokeObjectURL = vi.fn();

describe("attachments", () => {
  it("loads a video only when asked and then shows a player", async () => {
    fileObjectUrl.mockResolvedValue("blob:video");
    render(<AttachmentList attachments={[{ fileId: "v", name: "clip.mp4", size: 1000, contentType: "video/mp4", inline: true }]} />);
    expect(fileObjectUrl).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "files.play" }));
    expect((await screen.findByLabelText("clip.mp4")).tagName).toBe("VIDEO");
  });

  it("offers opening a PDF and downloading anything, but shows nothing inline for unsafe types", () => {
    render(<AttachmentList attachments={[
      { fileId: "p", name: "plan.pdf", size: 1000, contentType: "application/pdf", inline: true },
      { fileId: "h", name: "page.html", size: 10, contentType: "text/plain", inline: false },
    ]} />);
    expect(screen.getByRole("button", { name: "files.openFile" })).toBeTruthy();
    expect(screen.getAllByRole("button", { name: "files.download" })).toHaveLength(2);
    expect(fileObjectUrl).not.toHaveBeenCalled();
  });

  it("shows a PDF in the message only when asked, and hides it again", async () => {
    fileObjectUrl.mockResolvedValue("blob:pdf");
    render(<AttachmentList attachments={[{ fileId: "p", name: "plan.pdf", size: 1000, contentType: "application/pdf", inline: true }]} />);
    expect(fileObjectUrl).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "files.showPreview" }));
    const frame = await screen.findByTitle("files.pdfPreview");
    expect(frame.getAttribute("src")).toBe("blob:pdf");
    fireEvent.click(screen.getByRole("button", { name: "files.hidePreview" }));
    expect(screen.queryByTitle("files.pdfPreview")).toBeNull();
    expect(URL.revokeObjectURL).toHaveBeenCalledWith("blob:pdf");
  });

  it("releases a PDF that finishes loading after the message left the screen", async () => {
    let finish: (url: string) => void = () => undefined;
    fileObjectUrl.mockReturnValue(new Promise<string>((resolve) => { finish = resolve; }));
    const { unmount } = render(<AttachmentList attachments={[{ fileId: "p", name: "plan.pdf", size: 1000, contentType: "application/pdf", inline: true }]} />);
    fireEvent.click(screen.getByRole("button", { name: "files.showPreview" }));
    unmount();
    finish("blob:late");
    await vi.waitFor(() => expect(URL.revokeObjectURL).toHaveBeenCalledWith("blob:late"));
  });

  it("shares an image from its bar or its right-click menu: copy it, copy a link, download it (T-491)", async () => {
    fileObjectUrl.mockResolvedValue("blob:photo");
    downloadFile.mockResolvedValue(undefined);
    const write = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, "clipboard", { configurable: true, value: { write } });
    vi.stubGlobal("ClipboardItem", class { constructor(public items: Record<string, Blob>) {} });
    fileBlob.mockResolvedValue(new Blob(["png"], { type: "image/png" }));
    const onCopyLink = vi.fn().mockResolvedValue(undefined);
    render(<AttachmentList attachments={[{ fileId: "i", name: "photo.png", size: 1000, contentType: "image/png", inline: true }]} onCopyLink={onCopyLink} />);
    const image = await screen.findByAltText("photo.png");

    fireEvent.click(screen.getByRole("button", { name: "files.copyImage" }));
    await waitFor(() => expect(write).toHaveBeenCalledTimes(1));
    expect(await screen.findByText("files.imageCopied")).toBeTruthy();

    fireEvent.contextMenu(image);
    const menu = screen.getByRole("menu");
    expect(Array.from(menu.querySelectorAll("button")).map((b) => b.textContent)).toEqual(["files.copyImage", "chat.copyLink", "files.download"]);
    fireEvent.click(screen.getByRole("menuitem", { name: "chat.copyLink" }));
    expect(onCopyLink).toHaveBeenCalled();
    expect(screen.queryByRole("menu")).toBeNull();

    fireEvent.click(screen.getByRole("button", { name: "files.download" }));
    expect(downloadFile).toHaveBeenCalledWith("i", "photo.png");
    vi.unstubAllGlobals();
  });
});
