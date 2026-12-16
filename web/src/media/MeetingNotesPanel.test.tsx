import { act, cleanup, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";

const handlers = new Set<(event: { type: string; payload: unknown }) => void>();
vi.mock("../realtime/gateway", () => ({
  onEvent: (handler: (event: { type: string; payload: unknown }) => void) => { handlers.add(handler); return () => handlers.delete(handler); },
}));
vi.mock("../modules/chat/RichEditor", () => import("../modules/chat/richEditorStub"));
const notes = vi.fn();
vi.mock("../api/meetings", async (original) => ({
  ...(await original<typeof import("../api/meetings")>()),
  meetingsApi: { notes: (id: string) => notes(id), saveNotes: vi.fn() },
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); handlers.clear(); });

const { useSession } = await import("../store/session");
const { MeetingNotesPanel } = await import("./MeetingNotesPanel");

describe("meeting notes beside the call", () => {
  it("shows the meeting's notes and reloads them when someone else saves", async () => {
    notes.mockResolvedValueOnce({ html: "<p>Agenda one</p>", text: "Agenda one", version: 1, updatedBy: "an", updatedAt: "2026-12-06T08:00:00Z" });
    render(<MeetingNotesPanel meetingId="m1" onClose={() => undefined} />);
    expect(await screen.findByText("Agenda one")).toBeTruthy();
    expect(screen.getByRole("complementary", { name: "Meeting notes" })).toBeTruthy();

    notes.mockResolvedValueOnce({ html: "<p>Agenda two</p>", text: "Agenda two", version: 2, updatedBy: "bo", updatedAt: "2026-12-06T08:05:00Z" });
    act(() => handlers.forEach((h) => h({ type: "meeting.notes", payload: { meetingId: "other" } })));
    act(() => handlers.forEach((h) => h({ type: "meeting.notes", payload: { meetingId: "m1" } })));
    expect(await screen.findByText("Agenda two")).toBeTruthy();
    await waitFor(() => expect(notes).toHaveBeenCalledTimes(2));
  });

  it("names its editor for the meeting's notes, not a channel's (BUG-116)", async () => {
    notes.mockResolvedValueOnce({ html: "", text: "", version: 0, updatedBy: null, updatedAt: null });
    render(<MeetingNotesPanel meetingId="m1" onClose={() => undefined} />);
    (await screen.findByRole("button", { name: "Edit the note" })).click();
    expect(await screen.findByRole("textbox", { name: "Meeting notes" })).toBeTruthy();
  });
});

describe("a meeting policy without shared notes (T-616)", () => {
  it("shows the notes without the edit button", async () => {
    const before = useSession.getState().me;
    useSession.setState({ me: { ...(before ?? {}), sharedNotes: false } as NonNullable<typeof before> });
    notes.mockResolvedValueOnce({ html: "<p>Agenda one</p>", text: "Agenda one", version: 1, updatedBy: "an", updatedAt: "2026-12-06T08:00:00Z" });
    render(<MeetingNotesPanel meetingId="m1" onClose={() => undefined} />);
    expect(await screen.findByText("Agenda one")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Edit the note" })).toBeNull();
    useSession.setState({ me: before });
  });

  it("opens the notes in a window of their own beside the call (T-702)", async () => {
    notes.mockResolvedValueOnce({ html: "", text: "", version: 0, updatedBy: null, updatedAt: null });
    const open = vi.spyOn(window, "open").mockReturnValue(null);
    const onClose = vi.fn();
    render(<MeetingNotesPanel meetingId="m 1" onClose={onClose} />);
    (await screen.findByRole("button", { name: "Open in new window" })).click();
    expect(open).toHaveBeenCalledWith(`${window.location.origin}/meeting-notes/m%201?popout=1`, "bc-notes-m 1", expect.stringContaining("popup"));
    expect(onClose).toHaveBeenCalled();
    open.mockRestore();
  });
});
