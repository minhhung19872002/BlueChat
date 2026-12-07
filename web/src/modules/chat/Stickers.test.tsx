import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
const { addSticker, deleteSticker, stickerImage } = vi.hoisted(() => ({
  addSticker: vi.fn().mockResolvedValue(undefined), deleteSticker: vi.fn().mockResolvedValue(undefined), stickerImage: vi.fn().mockResolvedValue("blob:sticker"),
}));
const key = "sticker:0b9e2c1a-8d1f-4c3a-9b8e-1f2a3b4c5d6e";
vi.mock("../../api/stickers", async (original) => ({
  ...(await original<typeof import("../../api/stickers")>()),
  addSticker, deleteSticker, stickerImage,
  useStickers: () => ({ enabled: true, canUpload: true, stickers: [
    { id: "s1", name: "Mèo vẫy tay", key, createdBy: null, canDelete: true },
    { id: "s2", name: "Cảm ơn", key: "sticker:s2", createdBy: null, canDelete: false },
  ] }),
}));
vi.mock("../../api/customEmojis", () => ({ customEmojiImage: vi.fn(), isCustomEmoji: () => false, useCustomEmojis: () => null }));
afterEach(cleanup);
const { StickerPicker } = await import("./StickerPicker");
const { SafeHtml, sanitizeMessageHtml } = await import("./SafeHtml");
const { stickerMessage } = await import("../../api/stickers");

describe("organisation stickers", () => {
  it("are found by name, picked, added and removed by those who may", async () => {
    const onPick = vi.fn();
    // Inside the composer's form, as in the app: adding must not submit it (a nested form reloaded the page in real browsers).
    const outer = vi.fn((event: { preventDefault: () => void }) => event.preventDefault());
    const { container } = render(<form onSubmit={outer}><StickerPicker onPick={onPick} onClose={vi.fn()} /></form>);
    expect(container.querySelectorAll("form form")).toHaveLength(0);
    fireEvent.change(screen.getByRole("searchbox", { name: "sticker.search" }), { target: { value: "mèo" } });
    expect(screen.queryByRole("button", { name: "sticker.send" })).toBeTruthy();
    expect(screen.getAllByRole("button", { name: "sticker.send" })).toHaveLength(1);
    fireEvent.click(screen.getByRole("button", { name: "sticker.send" }));
    expect(onPick).toHaveBeenCalledWith(expect.objectContaining({ key }));

    fireEvent.change(screen.getByRole("textbox", { name: "sticker.name" }), { target: { value: " Vỗ tay " } });
    const file = new File([new Uint8Array([0x89, 0x50])], "clap.png", { type: "image/png" });
    fireEvent.change(screen.getByLabelText("sticker.image"), { target: { files: [file] } });
    fireEvent.click(screen.getByRole("button", { name: "sticker.add" }));
    await waitFor(() => expect(addSticker).toHaveBeenCalledWith("Vỗ tay", file));
    expect(outer).not.toHaveBeenCalled();
    expect(screen.getAllByRole("button", { name: "sticker.delete" })).toHaveLength(1);
    fireEvent.click(screen.getByRole("button", { name: "sticker.delete" }));
    await waitFor(() => expect(deleteSticker).toHaveBeenCalledWith("s1"));
  });

  it("travel as a message holding the sticker alone and show its image to readers", async () => {
    const message = stickerMessage({ key, name: "Mèo <vẫy>" });
    expect(message.text).toBe("Mèo <vẫy>");
    expect(message.html).toBe(`<p><span data-type="sticker" data-id="${key}">Mèo &lt;vẫy&gt;</span></p>`);
    expect(sanitizeMessageHtml(`<span data-type="sticker" data-id="sticker:../x">a</span>`)).not.toContain("data-id");
    render(<SafeHtml html={message.html} />);
    await waitFor(() => expect(screen.getByRole("img", { name: "Mèo <vẫy>" }).getAttribute("src")).toBe("blob:sticker"));
    expect(stickerImage).toHaveBeenCalledWith(key);
  });
});
