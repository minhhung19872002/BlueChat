import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ReactorsCard } from "./ReactorsCard";

vi.mock("../../presence/PersonPhoto", () => ({ PersonFace: ({ userId }: { userId?: string }) => <i className="bc-person-face">{userId ?? "none"}</i> }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "vi" } }) }));
vi.mock("./EmojiPicker", () => ({ emojiName: (emoji: string, language: string) => Promise.resolve(emoji === "❤️" && language === "vi" ? "Trái tim đỏ" : null) }));
afterEach(cleanup);

describe("who reacted, when pointing at a reaction (T-470)", () => {
  it("shows the reaction's name and each person with their initials", async () => {
    render(<ReactorsCard emoji="❤️" people={["Bạn", "Lan Nguyen"]} ids={["me"]}><button type="button">❤️ 2</button></ReactorsCard>);
    fireEvent.mouseEnter(screen.getByRole("button", { name: "❤️ 2" }));
    expect(await screen.findByText("Lan Nguyen")).toBeTruthy();
    expect(await screen.findByText(/Trái tim đỏ/)).toBeTruthy();
    // With their id, their photo (T-975).
    expect([...document.querySelectorAll(".bc-person-face")].map((a) => a.textContent)).toEqual(["me", "none"]);
  });

  it("adds nothing when nobody is known", () => {
    render(<ReactorsCard emoji="👍" people={[]}><button type="button">👍 1</button></ReactorsCard>);
    fireEvent.mouseEnter(screen.getByRole("button", { name: "👍 1" }));
    expect(document.querySelector(".bc-reactors")).toBeNull();
  });
});
