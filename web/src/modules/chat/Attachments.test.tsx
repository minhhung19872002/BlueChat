import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { AttachmentList } from "./Attachments";

const { fileObjectUrl } = vi.hoisted(() => ({ fileObjectUrl: vi.fn() }));
vi.mock("../../api/tus", () => ({ fileObjectUrl }));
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
});
