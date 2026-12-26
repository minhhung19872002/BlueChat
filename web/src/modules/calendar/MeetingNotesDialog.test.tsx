import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

vi.mock("../../realtime/gateway", () => ({ onEvent: () => () => undefined }));
vi.mock("../chat/RichEditor", () => import("../chat/richEditorStub"));
const notes = vi.fn();
const saveNotes = vi.fn();
vi.mock("../../api/meetings", async (original) => ({
  ...(await original<typeof import("../../api/meetings")>()),
  meetingsApi: { notePeople: () => Promise.resolve([]), notes: (id: string) => notes(id), saveNotes: (id: string, html: string, base: number) => saveNotes(id, html, base) },
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { MeetingNotesDialog } = await import("./MeetingNotesDialog");
const meeting = { id: "m1", title: "Planning" } as Parameters<typeof MeetingNotesDialog>[0]["meeting"];

describe("meeting notes from the Calendar (T-697)", () => {
  it("opens the meeting's shared notes before or after it, to read and edit", async () => {
    notes.mockResolvedValueOnce({ html: "<p>Agenda: budget</p>", text: "Agenda: budget", version: 3, updatedBy: null, updatedAt: null });
    const onClose = vi.fn();
    render(<MeetingNotesDialog meeting={meeting} onClose={onClose} />);
    expect(screen.getByRole("dialog", { name: "Notes: Planning" })).toBeTruthy();
    expect(await screen.findByText("Agenda: budget")).toBeTruthy();
    expect(notes).toHaveBeenCalledWith("m1");
    fireEvent.click(screen.getByRole("button", { name: "Edit the note" }));
    expect(await screen.findByRole("textbox", { name: "Meeting notes" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Close" }));
    await waitFor(() => expect(onClose).toHaveBeenCalled());
  });
});
