import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { AttachmentList, ImageShareContext } from "./Attachments";
import { qrScreening } from "./qrScreen";

const { fileObjectUrl, fileBlob } = vi.hoisted(() => ({ fileObjectUrl: vi.fn(), fileBlob: vi.fn() }));
vi.mock("../../api/tus", () => ({ fileObjectUrl, fileBlob }));
const { previewUrl } = vi.hoisted(() => ({ previewUrl: vi.fn((): Promise<string> => Promise.reject(new Error("none"))) }));
vi.mock("../../api/filePreview", () => ({ previewUrl, messageImageUrl: (id: string) => previewUrl().catch(() => fileObjectUrl(id) as Promise<string>) }));
const { downloadFile } = vi.hoisted(() => ({ downloadFile: vi.fn() }));
vi.mock("../../store/downloads", () => ({ downloadFile }));
const { setFileAltText } = vi.hoisted(() => ({ setFileAltText: vi.fn() }));
vi.mock("../../api/client", () => ({ api: { setFileAltText } }));
const { markFileOpened } = vi.hoisted(() => ({ markFileOpened: vi.fn() }));
vi.mock("../../api/fileOpens", () => ({ markFileOpened }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });
URL.revokeObjectURL = vi.fn();

describe("attachments", () => {
  it("shows the small picture of an image, and the whole image when it is screened for QR codes (T-924)", async () => {
    previewUrl.mockResolvedValueOnce("blob:small");
    const image = { fileId: "i1", name: "site.png", size: 9_000_000, contentType: "image/png", inline: true };
    const view = render(<AttachmentList attachments={[image]} />);
    expect((await screen.findByAltText("site.png")).getAttribute("src")).toBe("blob:small");
    expect(fileObjectUrl).not.toHaveBeenCalled();
    view.unmount();

    previewUrl.mockClear();
    fileObjectUrl.mockResolvedValue("blob:whole");
    render(<AttachmentList attachments={[image]} screenQr />);
    await waitFor(() => expect(fileObjectUrl).toHaveBeenCalledWith("i1"));
    expect(previewUrl).not.toHaveBeenCalled();
  });

  it("shows a frame of a video and plays it when asked (T-924)", async () => {
    previewUrl.mockResolvedValueOnce("blob:frame");
    fileObjectUrl.mockResolvedValue("blob:video");
    const { container } = render(<AttachmentList attachments={[{ fileId: "v", name: "clip.mp4", size: 1000, contentType: "video/mp4", inline: true }]} />);
    await waitFor(() => expect(container.querySelector("img")?.getAttribute("src")).toBe("blob:frame"));
    expect(fileObjectUrl).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "files.play" }));
    expect((await screen.findByLabelText("clip.mp4")).tagName).toBe("VIDEO");
  });

  it("shows an image by its alt text, and lets its sender change it after sending (T-707)", async () => {
    fileObjectUrl.mockResolvedValue("blob:chart");
    setFileAltText.mockResolvedValue({});
    const image = { fileId: "i1", name: "chart.png", size: 10, contentType: "image/png", inline: true, altText: "Sales by month" };
    const view = render(<AttachmentList attachments={[image]} />);
    expect(await screen.findByAltText("Sales by month")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "files.editAltTextOf" })).toBeNull();
    view.unmount();

    render(<AttachmentList attachments={[image]} editAltText />);
    fireEvent.click(await screen.findByRole("button", { name: "files.editAltTextOf" }));
    const box = screen.getByLabelText("files.altText") as HTMLTextAreaElement;
    expect(box.value).toBe("Sales by month");
    expect(box.maxLength).toBe(240);
    fireEvent.change(box, { target: { value: "Sales by month, 2026" } });
    fireEvent.click(screen.getByRole("button", { name: "files.altTextSave" }));
    await waitFor(() => expect(setFileAltText).toHaveBeenCalledWith("i1", "Sales by month, 2026"));
    await waitFor(() => expect(screen.queryByLabelText("files.altText")).toBeNull());
  });

  it("loads a video only when asked and then shows a player", async () => {
    fileObjectUrl.mockResolvedValue("blob:video");
    render(<AttachmentList attachments={[{ fileId: "v", name: "clip.mp4", size: 1000, contentType: "video/mp4", inline: true }]} />);
    expect(fileObjectUrl).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "files.play" }));
    expect(markFileOpened).toHaveBeenCalledWith("v"); // playing it opens it (T-708)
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

  it("blurs an image with a QR code from outside the organisation until shown, and only such images (T-496)", async () => {
    fileObjectUrl.mockImplementation((id: string) => Promise.resolve(`blob:${id}`));
    const detect = vi.spyOn(qrScreening, "detect").mockImplementation((url) => Promise.resolve(url === "blob:qr"));
    const image = (fileId: string) => ({ fileId, name: `${fileId}.png`, size: 1000, contentType: "image/png", inline: true });
    const view = render(<AttachmentList attachments={[image("qr"), image("cat")]} screenQr />);
    expect(await screen.findByRole("note")).toBeTruthy();
    expect(screen.getByRole("note").textContent).toContain("files.qrHidden");
    // The other image has no code: shown as usual; the coded one is not shown as an image yet.
    await waitFor(() => expect(screen.getByAltText("cat.png")).toBeTruthy());
    expect(screen.queryByAltText("qr.png")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "files.qrShowNamed" }));
    expect(screen.getByAltText("qr.png")).toBeTruthy();
    expect(screen.queryByRole("note")).toBeNull();
    view.unmount();

    // Shown once is shown for this page; from inside the organisation nothing is looked at.
    detect.mockClear();
    render(<AttachmentList attachments={[image("qr"), image("other")]} />);
    await waitFor(() => expect(screen.getByAltText("other.png")).toBeTruthy());
    expect(detect).not.toHaveBeenCalled();
    detect.mockRestore();
  });

  it("shares an image to another chat or channel from its bar or its menu, where sharing is offered (T-542)", async () => {
    fileObjectUrl.mockResolvedValue("blob:photo");
    const share = vi.fn();
    const attachments = [{ fileId: "i", name: "photo.png", size: 1000, contentType: "image/png", inline: true }];
    render(<ImageShareContext.Provider value={share}><AttachmentList attachments={attachments} /></ImageShareContext.Provider>);
    const image = await screen.findByAltText("photo.png");
    fireEvent.click(screen.getByRole("button", { name: "files.shareImageTo" }));
    expect(share).toHaveBeenCalledWith({ fileId: "i", name: "photo.png" });
    fireEvent.contextMenu(image);
    fireEvent.click(screen.getByRole("menuitem", { name: "files.shareImageTo" }));
    expect(share).toHaveBeenCalledTimes(2);
    expect(screen.queryByRole("menu")).toBeNull();
    cleanup();
    render(<AttachmentList attachments={attachments} />);
    await screen.findByAltText("photo.png");
    expect(screen.queryByRole("button", { name: "files.shareImageTo" })).toBeNull();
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
