import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ChannelNotePanel } from "./ChannelNotePanel";

vi.mock("../chat/RichEditor", () => import("../chat/richEditorStub"));
vi.mock("../../api/client", () => ({
  ApiError: class ApiError extends Error {
    constructor(public readonly status: number, public readonly code: string, public readonly title: string) { super(code); }
  },
}));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(cleanup);

const note = { html: "<p>Rules</p>", text: "Rules", version: 3, updatedBy: "u1", updatedAt: "2026-11-29T00:00:00Z" };
const base = { loading: false, canEdit: true, nameOf: () => "Lan", formatTime: () => "today", onReload: vi.fn(), onLeave: () => undefined };

describe("channel note", () => {
  it("shows the note and saves an edit from the version it started from", async () => {
    const onSave = vi.fn().mockResolvedValue(undefined);
    render(<ChannelNotePanel {...base} note={note} onSave={onSave} />);
    expect(screen.getByText("Rules")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "notes.edit" }));
    fireEvent.change(screen.getByRole("textbox", { name: "notes.editor" }), { target: { value: "<p>New rules</p>" } });
    fireEvent.click(screen.getByRole("button", { name: "teams.save" }));
    await waitFor(() => expect(onSave).toHaveBeenCalledWith("<p>New rules</p>", 3));
    expect(screen.queryByRole("textbox", { name: "notes.editor" })).toBeNull();
  });

  it("keeps the edit and offers to reload when someone saved meanwhile; readers cannot edit", async () => {
    const { ApiError } = await import("../../api/client");
    const onReload = vi.fn();
    const onSave = vi.fn().mockRejectedValue(new ApiError(409, "note_changed", "Someone saved"));
    const { rerender } = render(<ChannelNotePanel {...base} note={note} onSave={onSave} onLeave={() => undefined} onReload={onReload} />);
    fireEvent.click(screen.getByRole("button", { name: "notes.edit" }));
    fireEvent.click(screen.getByRole("button", { name: "teams.save" }));
    expect(await screen.findByRole("alert")).toBeTruthy();
    expect(screen.getByRole("textbox", { name: "notes.editor" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "notes.reload" }));
    expect(onReload).toHaveBeenCalled();
    rerender(<ChannelNotePanel {...base} canEdit={false} note={note} onSave={onSave} onLeave={() => undefined} onReload={onReload} />);
    expect(screen.queryByRole("button", { name: "notes.edit" })).toBeNull();
  });

  it("does not replace what someone saved while I was writing, though the newer version is already loaded (BUG-295)", async () => {
    const onSave = vi.fn().mockResolvedValue(undefined);
    const { rerender } = render(<ChannelNotePanel {...base} note={note} onSave={onSave} />);
    fireEvent.click(screen.getByRole("button", { name: "notes.edit" }));
    fireEvent.change(screen.getByRole("textbox", { name: "notes.editor" }), { target: { value: "<p>Mine</p>" } });
    rerender(<ChannelNotePanel {...base} note={{ ...note, html: "<p>Theirs</p>", version: 4 }} onSave={onSave} />);
    fireEvent.click(screen.getByRole("button", { name: "teams.save" }));
    // Version 3 is what I started from: the server refuses it, so nothing is lost.
    await waitFor(() => expect(onSave).toHaveBeenCalledWith("<p>Mine</p>", 3));
  });
});
