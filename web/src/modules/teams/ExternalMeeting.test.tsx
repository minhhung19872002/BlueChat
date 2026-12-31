import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

vi.mock("../../media/CallView", () => ({ CallView: ({ cartCaptions }: { cartCaptions?: boolean }) => <p>{cartCaptions ? "with captions" : "call view"}</p> }));
afterEach(cleanup);
const { ExternalMeeting } = await import("./ExternalMeeting");

describe("a suspected organiser in the meeting (T-520)", () => {
  it("keeps the warning over the meeting with a way to leave, and shows none otherwise", () => {
    const connection = { subscribe: (listener: (s: object) => void) => { listener({}); return () => undefined; }, leave: vi.fn() };
    const left = vi.fn();
    const { rerender } = render(<ExternalMeeting connection={connection as never} ticket={{ callId: "c1" } as never} onLeave={left} suspectedOrganizer="IT Helpdesk" />);
    expect(screen.getByRole("alert").textContent).toContain("IT Helpdesk, may be posing as someone else");
    fireEvent.click(screen.getByRole("button", { name: "Leave" }));
    expect(connection.leave).toHaveBeenCalled();
    expect(left).toHaveBeenCalled();
    rerender(<ExternalMeeting connection={connection as never} ticket={{ callId: "c1" } as never} onLeave={left} />);
    expect(screen.queryByRole("alert")).toBeNull();
    expect(screen.getByText("call view")).toBeTruthy();
    // Another organisation's meeting with a captioner (T-1038).
    rerender(<ExternalMeeting connection={connection as never} ticket={{ callId: "c1", cartCaptions: true } as never} onLeave={left} />);
    expect(screen.getByText("with captions")).toBeTruthy();
  });
});
