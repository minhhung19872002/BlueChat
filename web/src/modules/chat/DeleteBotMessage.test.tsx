import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { ChatMessageItem } from "./ChatMessageItem";

afterEach(cleanup);

describe("deleting a bot's message (T-631)", () => {
  it("offers Delete on an app's message only when the messaging policy allows it", () => {
    const onDeleteBot = vi.fn();
    const appMessage = { id: "m1", author: "HelpBot", text: "No alerts", files: [], own: false, byApp: true };
    const { rerender } = render(<ChatMessageItem message={appMessage} actions={{ onDeleteBot }} />);
    fireEvent.click(screen.getByRole("button", { name: "Delete message" }));
    expect(onDeleteBot).toHaveBeenCalledWith("m1");

    // A person's message, an already deleted one, or no policy: nothing to delete.
    rerender(<ChatMessageItem message={{ ...appMessage, byApp: false }} actions={{ onDeleteBot }} />);
    expect(screen.queryByRole("button", { name: "Delete message" })).toBeNull();
    rerender(<ChatMessageItem message={{ ...appMessage, deleted: true }} actions={{ onDeleteBot }} />);
    expect(screen.queryByRole("button", { name: "Delete message" })).toBeNull();
    rerender(<ChatMessageItem message={appMessage} actions={{}} />);
    expect(screen.queryByRole("button", { name: "Delete message" })).toBeNull();
  });
});
