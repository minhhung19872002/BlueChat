import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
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
  it("sends a bot card's inputs with the action's data, and asks for a required input first (T-212)", async () => {
    const onAction = vi.fn().mockResolvedValue(true);
    render(<AdaptiveCard onAction={onAction} card={{
      type: "AdaptiveCard", version: "1.5",
      body: [{ type: "Input.Text", id: "note", label: "Note", isRequired: true }, { type: "Input.Toggle", id: "urgent", title: "Urgent" },
        { type: "Input.ChoiceSet", id: "rating", label: "Rating", value: "3", choices: [{ title: "Good", value: "5" }, { title: "Fine", value: "3" }] }],
      actions: [{ type: "Action.Execute", title: "Send", verb: "rate", data: { survey: 7 } }, { type: "Action.Submit", title: "Skip", associatedInputs: "none", data: { skip: true } }],
    }} />);
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    expect(onAction).not.toHaveBeenCalled();
    expect(screen.getByLabelText("Note").getAttribute("aria-invalid")).toBe("true");
    fireEvent.change(screen.getByLabelText("Note"), { target: { value: "fast" } });
    fireEvent.click(screen.getByLabelText("Urgent"));
    fireEvent.change(screen.getByLabelText("Rating"), { target: { value: "5" } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    expect(onAction).toHaveBeenLastCalledWith({ type: "Action.Execute", verb: "rate", data: { survey: 7 }, inputs: { note: "fast", urgent: "true", rating: "5" } });
    await waitFor(() => expect(screen.getByRole("status").textContent).toBe("Sent to the app."));
    fireEvent.click(screen.getByRole("button", { name: "Skip" }));
    expect(onAction).toHaveBeenLastCalledWith({ type: "Action.Submit", verb: undefined, data: { skip: true }, inputs: {} });
  });

  it("shows a card's actions to send back as unavailable where nothing receives them", () => {
    render(<AdaptiveCard card={{ type: "AdaptiveCard", version: "1.5", body: [], actions: [{ type: "Action.Execute", title: "Go" }] }} />);
    expect((screen.getByRole("button", { name: "Go" }) as HTMLButtonElement).disabled).toBe(true);
  });
});
