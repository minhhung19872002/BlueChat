import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { AdaptiveCard } from "./AdaptiveCard";

afterEach(cleanup);

const card = {
  type: "AdaptiveCard", version: "1.5",
  body: [
    { type: "TextBlock", text: "Build **42** failed, see [the log](https://ci.example.test/42) or [this](javascript:alert(1))", weight: "bolder" },
    { type: "FactSet", facts: [{ title: "Branch", value: "main" }] },
    { type: "TextBlock", id: "more", text: "Hidden details", isVisible: false },
    { type: "ColumnSet", columns: [{ type: "Column", width: "auto", items: [{ type: "Image", url: "https://img.example.test/a.png", altText: "Avatar" }] }] },
  ],
  actions: [
    { type: "Action.OpenUrl", title: "Open", url: "https://ci.example.test/42" },
    { type: "Action.ToggleVisibility", title: "More", targetElements: ["more"] },
    { type: "Action.ShowCard", title: "Comment", card: { type: "AdaptiveCard", body: [{ type: "TextBlock", text: "Inside the shown card" }] } },
  ],
};

describe("Adaptive Card renderer", () => {
  it("shows text with its small Markdown, facts, images and links that open safely, never a script link", () => {
    render(<AdaptiveCard card={card} />);
    expect(screen.getByText("42").tagName).toBe("STRONG");
    const log = screen.getByRole("link", { name: "the log" });
    expect(log.getAttribute("href")).toBe("https://ci.example.test/42");
    expect(screen.queryByRole("link", { name: "this" })).toBeNull();
    expect(screen.getByText(/\[this\]\(javascript:alert\(1\)\)/)).toBeTruthy();
    expect(screen.getByText("Branch").tagName).toBe("DT");
    expect(screen.getByRole("img", { name: "Avatar" }).getAttribute("referrerpolicy")).toBe("no-referrer");
    const open = screen.getByRole("link", { name: "Open" });
    expect([open.getAttribute("target"), open.getAttribute("rel")]).toEqual(["_blank", "noopener noreferrer"]);
  });

  it("toggles hidden elements and shows a card in place", () => {
    render(<AdaptiveCard card={card} />);
    expect(screen.queryByText("Hidden details")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "More" }));
    expect(screen.getByText("Hidden details")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "More" }));
    expect(screen.queryByText("Hidden details")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Comment" }));
    expect(screen.getByText("Inside the shown card")).toBeTruthy();
    expect(screen.getByRole("button", { name: "Comment" }).getAttribute("aria-expanded")).toBe("true");
  });
});
