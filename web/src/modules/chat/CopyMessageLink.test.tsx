import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { ChatMessageItem } from "./ChatMessageItem";
import { messageLink } from "./messageLink";

afterEach(cleanup);

describe("copy a link to a message (T-354)", () => {
  it("copies and says so, says when it failed, and is not offered on system lines", async () => {
    const onCopyLink = vi.fn().mockResolvedValueOnce(undefined).mockRejectedValueOnce(new Error("no clipboard"));
    const { rerender } = render(<ChatMessageItem message={{ id: "m1", author: "Ben", text: "hi", files: [], own: false }} actions={{ onCopyLink }} />);
    fireEvent.click(screen.getByRole("button", { name: "Copy link" }));
    expect((await screen.findByRole("status")).textContent).toBe("Link copied");
    expect(onCopyLink).toHaveBeenCalledWith("m1");
    fireEvent.click(screen.getByRole("button", { name: "Copy link" }));
    expect((await screen.findByText("Couldn't copy the link. Try again.")).getAttribute("role")).toBe("status");
    rerender(<ChatMessageItem message={{ id: "m2", author: "", text: "Ann joined", files: [], own: false, system: true }} actions={{ onCopyLink }} />);
    expect(screen.queryByRole("button", { name: "Copy link" })).toBeNull();
  });

  it("links to the chat at the message, as the activity feed does", () => {
    expect(messageLink("c 1", 42, "m1")).toBe(`${window.location.origin}/chat?c=c%201&s=42&m=m1`);
  });
});
