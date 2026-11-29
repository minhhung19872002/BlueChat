import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { EmojiPicker } from "./EmojiPicker";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));

describe("EmojiPicker", () => {
  afterEach(cleanup);

  it("shows a group, searches by name across groups and picks", async () => {
    const onPick = vi.fn();
    render(<EmojiPicker label="pick" onPick={onPick} onClose={vi.fn()} />);
    expect(await screen.findByRole("button", { name: "grinning face" })).toBeTruthy();

    fireEvent.click(screen.getByRole("button", { name: "emoji.group.flags" }));
    expect(screen.getByRole("button", { name: "flag: Vietnam" })).toBeTruthy();

    fireEvent.change(screen.getByRole("searchbox", { name: "emoji.search" }), { target: { value: "rocket" } });
    fireEvent.click(screen.getByRole("button", { name: "rocket" }));
    expect(onPick).toHaveBeenCalledWith("🚀");

    fireEvent.change(screen.getByRole("searchbox", { name: "emoji.search" }), { target: { value: "zzzz" } });
    expect(screen.getByText("emoji.none")).toBeTruthy();
  });

  it("closes on Escape", async () => {
    const onClose = vi.fn();
    render(<EmojiPicker label="pick" onPick={vi.fn()} onClose={onClose} />);
    await screen.findByRole("button", { name: "grinning face" });
    fireEvent.keyDown(screen.getByRole("dialog", { name: "pick" }), { key: "Escape" });
    expect(onClose).toHaveBeenCalled();
  });
});
