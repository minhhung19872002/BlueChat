import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { EmojiPicker } from "./EmojiPicker";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
const { addCustomEmoji, deleteCustomEmoji } = vi.hoisted(() => ({ addCustomEmoji: vi.fn().mockResolvedValue(undefined), deleteCustomEmoji: vi.fn().mockResolvedValue(undefined) }));
vi.mock("../../api/customEmojis", () => ({
  addCustomEmoji, deleteCustomEmoji,
  isCustomEmoji: (value: string) => value.startsWith("custom:"),
  customEmojiImage: () => Promise.resolve("blob:emoji"),
  useCustomEmojis: (enabled = true) => enabled ? {
    enabled: true, canUpload: true,
    emojis: [{ id: "e1", name: "party-cat", key: "custom:e1", createdBy: null, canDelete: true }],
  } : null,
}));
afterEach(cleanup);

describe("EmojiPicker with the organisation's emojis", () => {
  it("offers them for reactions, adds a new one and deletes one", async () => {
    const onPick = vi.fn();
    render(<EmojiPicker custom label="pick" onPick={onPick} onClose={vi.fn()} />);
    fireEvent.click(await screen.findByRole("button", { name: "emoji.group.custom" }));
    fireEvent.click(screen.getByRole("button", { name: ":party-cat:" }));
    expect(onPick).toHaveBeenCalledWith("custom:e1");

    fireEvent.change(screen.getByRole("textbox", { name: "emoji.customName" }), { target: { value: "Wave" } });
    const file = new File([new Uint8Array([0x89, 0x50])], "wave.png", { type: "image/png" });
    fireEvent.change(screen.getByLabelText("emoji.customImage"), { target: { files: [file] } });
    fireEvent.click(screen.getByRole("button", { name: "emoji.customAdd" }));
    await waitFor(() => expect(addCustomEmoji).toHaveBeenCalledWith("wave", file));
    fireEvent.click(screen.getByRole("button", { name: "emoji.customDelete" }));
    await waitFor(() => expect(deleteCustomEmoji).toHaveBeenCalledWith("e1"));
  });

  it("keeps them out of pickers that insert text", async () => {
    render(<EmojiPicker label="pick" onPick={vi.fn()} onClose={vi.fn()} />);
    expect(await screen.findByRole("button", { name: "grinning face" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "emoji.group.custom" })).toBeNull();
  });
});
