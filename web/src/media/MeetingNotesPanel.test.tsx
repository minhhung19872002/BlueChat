import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";

const handlers = new Set<(event: { type: string; payload: unknown }) => void>();
vi.mock("../realtime/gateway", () => ({
  onEvent: (handler: (event: { type: string; payload: unknown }) => void) => { handlers.add(handler); return () => handlers.delete(handler); },
}));
vi.mock("../modules/chat/RichEditor", () => import("../modules/chat/richEditorStub"));
const notes = vi.fn();
const saveNotes = vi.fn();
const checkNoteItem = vi.fn();
const notePeople = vi.fn().mockResolvedValue([]);
vi.mock("../api/meetings", async (original) => ({
  ...(await original<typeof import("../api/meetings")>()),
  meetingsApi: { notes: (id: string) => notes(id), saveNotes: (...args: unknown[]) => saveNotes(...args),
    checkNoteItem: (...args: unknown[]) => checkNoteItem(...args), notePeople: (id: string) => notePeople(id) },
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); notePeople.mockResolvedValue([]); handlers.clear(); });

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

describe("checklists in meeting notes (T-982)", () => {
  const A = "11111111-1111-4111-8111-111111111111";
  const B = "22222222-2222-4222-8222-222222222222";
  const page = (a: boolean, b: boolean, intro = "Agenda") => `<p>${intro}</p><ul data-type="taskList"><li data-type="taskItem" data-checked="${a}" data-id="${A}"><p>One</p></li>`
    + `<li data-type="taskItem" data-checked="${b}" data-id="${B}"><p>Two</p></li></ul>`;
  const note = (html: string, version: number) => ({ html, text: "", version, updatedBy: "an", updatedAt: "2026-12-26T08:00:00Z" });
  const box = (name: string) => screen.getByRole<HTMLInputElement>("checkbox", { name });
  const heard = () => act(async () => handlers.forEach((h) => h({ type: "meeting.notes", payload: { meetingId: "m1" } })));

  it("ticks an item at once, keeps the keyboard on it, and names who saved last", async () => {
    notes.mockResolvedValue(note(page(false, true), 1));
    notePeople.mockResolvedValue([{ userId: "an", displayName: "An Nguyễn" }]);
    checkNoteItem.mockResolvedValue(note(page(true, true), 2));
    render(<MeetingNotesPanel meetingId="m1" onClose={() => undefined} />);
    expect(await screen.findByText(/Last saved by An Nguyễn/)).toBeTruthy();
    expect([box("Done: One").checked, box("Done: Two").checked]).toEqual([false, true]);
    box("Done: One").focus();
    fireEvent.click(box("Done: One"));
    await waitFor(() => expect(checkNoteItem).toHaveBeenCalledWith("m1", A, true));
    await waitFor(() => expect(document.querySelector(`[data-id='${A}']`)!.getAttribute("data-checked")).toBe("true"));
    expect(document.activeElement).toBe(box("Done: One"));
    // Copied text says what is done.
    expect(document.querySelector(".bc-message-body")!.textContent).toBe("Agenda\u2611 One\u2611 Two");
  });

  it("takes a tick back when it was not kept", async () => {
    const { ApiError } = await import("../api/client");
    notes.mockResolvedValue(note(page(false, false), 1));
    checkNoteItem.mockRejectedValue(new ApiError(404, "note_item_not_found", "Gone"));
    render(<MeetingNotesPanel meetingId="m1" onClose={() => undefined} />);
    await screen.findByText("One");
    fireEvent.click(box("Done: One"));
    expect(await screen.findByRole("alert")).toBeTruthy();
    expect(box("Done: One").checked).toBe(false);
  });

  it("shows readers what is done without letting them change it", async () => {
    const before = useSession.getState().me;
    useSession.setState({ me: { ...(before ?? {}), sharedNotes: false } as NonNullable<typeof before> });
    notes.mockResolvedValue(note(page(true, false), 1));
    render(<MeetingNotesPanel meetingId="m1" onClose={() => undefined} />);
    await screen.findByText("One");
    expect([box("Done: One").checked, box("Done: One").disabled, box("Done: Two").disabled]).toEqual([true, true, true]);
    useSession.setState({ me: before });
  });

  it("takes ticks made while I write into my text, heard of or not, and someone's words beside mine", async () => {
    const { ApiError } = await import("../api/client");
    notes.mockResolvedValueOnce(note(page(false, false), 1));
    render(<MeetingNotesPanel meetingId="m1" onClose={() => undefined} />);
    fireEvent.click(await screen.findByRole("button", { name: "Edit the note" }));
    const editor = screen.getByRole<HTMLTextAreaElement>("textbox", { name: "Meeting notes" });
    fireEvent.change(editor, { target: { value: page(false, false, "Mine") } });
    notes.mockResolvedValueOnce(note(page(true, false), 2));
    await heard();
    await waitFor(() => expect(editor.value).toBe(page(true, false, "Mine")));

    // The second tick is news only when the save is refused: it is taken along.
    saveNotes.mockRejectedValueOnce(new ApiError(409, "note_changed", "Changed")).mockResolvedValueOnce(note(page(true, true, "Mine"), 4));
    notes.mockResolvedValueOnce(note(page(true, true), 3));
    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    await waitFor(() => expect(saveNotes.mock.calls).toEqual([["m1", page(true, false, "Mine"), 2], ["m1", page(true, true, "Mine"), 3]]));
    expect(await screen.findByText("Mine")).toBeTruthy();

    // Someone's words join mine as soon as they are heard of (T-1041); saved is what I wrote, over the version that has them.
    fireEvent.click(screen.getByRole("button", { name: "Edit the note" }));
    const again = screen.getByRole<HTMLTextAreaElement>("textbox", { name: "Meeting notes" });
    fireEvent.change(again, { target: { value: page(true, true, "Mine too") } });
    notes.mockResolvedValue(note(page(true, true, "Theirs"), 5));
    await heard();
    await waitFor(() => expect(again.value).toContain("Theirs"));
    expect(again.value).toContain("Mine too");
    saveNotes.mockReset().mockResolvedValue(note(again.value, 6));
    const both = again.value;
    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    await waitFor(() => expect(saveNotes.mock.calls).toEqual([["m1", both, 5]]));
  });
});
