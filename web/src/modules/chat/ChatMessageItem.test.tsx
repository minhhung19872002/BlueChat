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
