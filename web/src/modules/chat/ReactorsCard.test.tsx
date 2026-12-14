import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ReactorsCard } from "./ReactorsCard";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "vi" } }) }));
vi.mock("./EmojiPicker", () => ({ emojiName: (emoji: string, language: string) => Promise.resolve(emoji === "❤️" && language === "vi" ? "Trái tim đỏ" : null) }));
afterEach(cleanup);

describe("who reacted, when pointing at a reaction (T-470)", () => {
  it("shows the reaction's name and each person with their initials", async () => {
    render(<ReactorsCard emoji="❤️" people={["Bạn", "Lan Nguyen"]}><button type="button">❤️ 2</button></ReactorsCard>);
    fireEvent.mouseEnter(screen.getByRole("button", { name: "❤️ 2" }));
    expect(await screen.findByText("Lan Nguyen")).toBeTruthy();
    expect(await screen.findByText(/Trái tim đỏ/)).toBeTruthy();
    expect([...document.querySelectorAll(".bc-reactors-avatar")].map((a) => a.textContent)).toEqual(["B", "LN"]);
  });

  it("adds nothing when nobody is known", () => {
    render(<ReactorsCard emoji="👍" people={[]}><button type="button">👍 1</button></ReactorsCard>);
    fireEvent.mouseEnter(screen.getByRole("button", { name: "👍 1" }));
    expect(document.querySelector(".bc-reactors")).toBeNull();
  });
});
