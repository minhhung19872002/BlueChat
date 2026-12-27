import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { MemoryRouter, useLocation } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ApiError } from "../../api/errors";
import "../../i18n";
import { ForwardedCopies, forwardedViews } from "./ForwardedCopies";
import { placePath } from "./SourceTime";

const messagePlace = vi.hoisted(() => vi.fn());
vi.mock("../../api/client", () => ({ api: { messagePlace: (...args: unknown[]) => messagePlace(...args) } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const At = () => { const at = useLocation(); return <p>{`at ${at.pathname}${at.search}`}</p>; };
const copy = { conversationId: "c0", messageId: "m0", senderId: "u3", senderName: "Chi", sentAt: "2026-12-20T07:00:00Z", bodyHtml: "", bodyText: "The figures" };
const show = () => render(<MemoryRouter><ForwardedCopies copies={forwardedViews([copy], "me", "You", () => "")} /><At /></MemoryRouter>);

describe("the original of a forwarded message (T-980)", () => {
  it("opens from the time it was sent", async () => {
    messagePlace.mockResolvedValue({ conversationId: "c0", messageId: "m0", sequence: 7, teamId: null, channelId: null });
    show();
    fireEvent.click(screen.getByRole("button"));
    expect(await screen.findByText("at /chat?c=c0&s=7&m=m0")).toBeTruthy();
    expect(messagePlace).toHaveBeenCalledWith("c0", "m0");
  });

  it("says so when I may not see it there, and stays put", async () => {
    messagePlace.mockRejectedValue(new ApiError(404, "message_not_found", "x"));
    show();
    fireEvent.click(screen.getByRole("button"));
    expect((await screen.findByRole("status")).textContent).toContain("isn't available to you");
    expect(screen.getByText("at /")).toBeTruthy();
    messagePlace.mockRejectedValue(new ApiError(500, "error", "x"));
    fireEvent.click(screen.getByRole("button"));
    expect(await screen.findByText(/could not be opened/)).toBeTruthy();
  });

  it("leads to a post, or to the reply in it", () => {
    const post = { conversationId: "p", messageId: "m", sequence: 1, teamId: "t", channelId: "k" };
    expect(placePath(post)).toBe("/teams?team=t&channel=k&post=p");
    expect(placePath({ ...post, sequence: 3 })).toBe("/teams?team=t&channel=k&post=p&reply=m");
  });

  it("is left out where the original can never be opened: another organisation's channel", () => {
    render(<ForwardedCopies copies={forwardedViews([copy], "me", "You", () => "", false)} />);
    expect(screen.queryByRole("button")).toBeNull();
  });
});
