import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { ChatMessageItem } from "./ChatMessageItem";

afterEach(cleanup);

describe("a supervisor deletes others' messages (T-674)", () => {
  it("offers Delete on someone else's message only to a supervisor, never on system lines or deleted messages", () => {
    const onDeleteAny = vi.fn();
    const message = { id: "m1", author: "Ben", text: "hi", files: [], own: false };
    const { rerender } = render(<ChatMessageItem message={message} actions={{}} />);
    expect(screen.queryByRole("button", { name: "Delete message" })).toBeNull();

    rerender(<ChatMessageItem message={message} actions={{ onDeleteAny }} />);
    fireEvent.click(screen.getByRole("button", { name: "Delete message" }));
    expect(onDeleteAny).toHaveBeenCalledWith("m1");

    rerender(<ChatMessageItem message={{ ...message, deleted: true }} actions={{ onDeleteAny }} />);
    expect(screen.queryByRole("button", { name: "Delete message" })).toBeNull();
    rerender(<ChatMessageItem message={{ ...message, system: true }} actions={{ onDeleteAny }} />);
    expect(screen.queryByRole("button", { name: "Delete message" })).toBeNull();
  });
});

describe("what opens under a message near the end of the chat (BUG-286)", () => {
  it("is scrolled to: the reactions, the reminder times, the report form and the editor", () => {
    const shown: string[] = [];
    const before = Element.prototype.scrollIntoView;
    Element.prototype.scrollIntoView = function (this: Element) { shown.push(this.className); };
    try {
      const actions = { onReact: vi.fn(async () => undefined), onRemind: vi.fn(async () => ({ dueAt: "2026-12-27T09:00:00Z" })), onReport: vi.fn(async () => undefined), onEdit: vi.fn(async () => undefined) };
      const message = { id: "m1", author: "Ben", text: "hi", files: [], own: false };
      const { rerender } = render(<ChatMessageItem message={message} actions={actions} />);
      fireEvent.click(screen.getByRole("button", { name: "Add a reaction" }));
      fireEvent.click(screen.getByRole("button", { name: "Remind me" }));
      fireEvent.click(screen.getByRole("button", { name: "Report this message" }));
      rerender(<ChatMessageItem message={{ ...message, own: true }} actions={actions} />);
      fireEvent.click(screen.getByRole("button", { name: "Edit message" }));
      expect(shown).toEqual(["bc-chat-reaction-picker", "bc-remind-menu", "bc-report-form", "bc-chat-edit"]);
    } finally {
      Element.prototype.scrollIntoView = before;
    }
  });
});
