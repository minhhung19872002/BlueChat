import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { EmojiPicker } from "./EmojiPicker";

const language = { current: "en" };
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: language.current } }) }));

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

  it("gives the chosen skin tone to emoji that have one", async () => {
    const onPick = vi.fn();
    render(<EmojiPicker label="pick" onPick={onPick} onClose={vi.fn()} />);
    await screen.findByRole("button", { name: "grinning face" });
    fireEvent.click(screen.getByRole("button", { name: "emoji.tones.5" }));
    fireEvent.change(screen.getByRole("searchbox", { name: "emoji.search" }), { target: { value: "thumbs up" } });
    fireEvent.click(screen.getByRole("button", { name: "thumbs up" }));
    expect(onPick).toHaveBeenCalledWith("👍🏿");
    fireEvent.change(screen.getByRole("searchbox", { name: "emoji.search" }), { target: { value: "rocket" } });
    fireEvent.click(screen.getByRole("button", { name: "rocket" }));
    expect(onPick).toHaveBeenLastCalledWith("🚀");
    fireEvent.click(screen.getByRole("button", { name: "emoji.tones.0" }));
  });

  it("finds emoji by Vietnamese names without accents and labels them in Vietnamese", async () => {
    language.current = "vi";
    const onPick = vi.fn();
    render(<EmojiPicker label="pick" onPick={onPick} onClose={vi.fn()} />);
    await screen.findByRole("button", { name: "mặt cười toe toét" });
    fireEvent.change(screen.getByRole("searchbox", { name: "emoji.search" }), { target: { value: "ten lua" } });
    fireEvent.click(screen.getByRole("button", { name: "tên lửa" }));
    expect(onPick).toHaveBeenCalledWith("🚀");
    language.current = "en";
  });

  it("matches English names whatever their capitals", async () => {
    render(<EmojiPicker label="pick" onPick={vi.fn()} onClose={vi.fn()} />);
    await screen.findByRole("button", { name: "grinning face" });
    fireEvent.change(screen.getByRole("searchbox", { name: "emoji.search" }), { target: { value: "vietnam" } });
    expect(screen.getByRole("button", { name: "flag: Vietnam" })).toBeTruthy();
  });
});
