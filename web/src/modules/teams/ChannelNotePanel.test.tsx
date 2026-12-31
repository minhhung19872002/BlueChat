import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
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
const base = { loading: false, canEdit: true, nameOf: () => "Lan", formatTime: () => "today", latest: vi.fn() };
const write = (html: string) => fireEvent.change(screen.getByRole("textbox", { name: "notes.editor" }), { target: { value: html } });

describe("channel note", () => {
  it("shows the note and saves what is written by itself, from the version it started from (T-1041)", async () => {
    vi.useFakeTimers();
    const onSave = vi.fn((html: string, version: number) => Promise.resolve({ ...note, html, version: version + 1 }));
    render(<ChannelNotePanel {...base} note={note} onSave={onSave} />);
    expect(screen.getByText("Rules")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "notes.edit" }));
    await act(() => vi.advanceTimersByTimeAsync(5000));
    expect(onSave).not.toHaveBeenCalled();
    write("<p>New</p>");
    write("<p>New rules</p>");
    await act(() => vi.advanceTimersByTimeAsync(2000));
    expect(onSave.mock.calls).toEqual([["<p>New rules</p>", 3]]);
    expect(screen.getByRole("status").textContent).toBe("notes.saved");
    // Still writing; Done saves the rest and shows the page.
    write("<p>New rules, all</p>");
    vi.useRealTimers();
    fireEvent.click(screen.getByRole("button", { name: "notes.done" }));
    await waitFor(() => expect(screen.queryByRole("textbox", { name: "notes.editor" })).toBeNull());
    expect(onSave.mock.calls.slice(1)).toEqual([["<p>New rules, all</p>", 4]]);
  });

  it("takes in what someone saved just before and saves both, and keeps the text when it cannot be saved", async () => {
    const { ApiError } = await import("../../api/client");
    const theirs = { ...note, html: "<p>Theirs</p>", version: 4 };
    const latest = vi.fn().mockResolvedValue(theirs);
    const onSave = vi.fn((html: string, version: number) => version < 4 ? Promise.reject(new ApiError(409, "note_changed", "Someone saved"))
      : Promise.resolve({ ...note, html, version: 5 }));
    const { rerender } = render(<ChannelNotePanel {...base} latest={latest} note={note} onSave={onSave} />);
    fireEvent.click(screen.getByRole("button", { name: "notes.edit" }));
    write("<p>Mine</p>");
    fireEvent.click(screen.getByRole("button", { name: "notes.done" }));
    await waitFor(() => expect(onSave.mock.calls).toEqual([["<p>Mine</p>", 3], ["<p>Mine</p><p>Theirs</p>", 4]]));
    await waitFor(() => expect(screen.queryByRole("textbox", { name: "notes.editor" })).toBeNull());

    onSave.mockReset().mockRejectedValue(new ApiError(403, "forbidden", "Not allowed"));
    fireEvent.click(screen.getByRole("button", { name: "notes.edit" }));
    write("<p>Mine again</p>");
    fireEvent.click(screen.getByRole("button", { name: "notes.done" }));
    expect((await screen.findByRole("alert")).textContent).toBe("Not allowed");
    expect(screen.getByRole<HTMLTextAreaElement>("textbox", { name: "notes.editor" }).value).toBe("<p>Mine again</p>");
    fireEvent.click(screen.getByRole("button", { name: "notes.discard" }));
    expect(screen.queryByRole("alert")).toBeNull();
    rerender(<ChannelNotePanel {...base} canEdit={false} note={note} onSave={onSave} />);
    expect(screen.queryByRole("button", { name: "notes.edit" })).toBeNull();
  });

  it("tries again when the server is out of reach for a while, without another letter", async () => {
    vi.useFakeTimers();
    const onSave = vi.fn().mockRejectedValueOnce(new Error("offline")).mockResolvedValue({ ...note, html: "<p>Mine</p>", version: 4 });
    render(<ChannelNotePanel {...base} note={note} onSave={onSave} />);
    fireEvent.click(screen.getByRole("button", { name: "notes.edit" }));
    write("<p>Mine</p>");
    await act(() => vi.advanceTimersByTimeAsync(2000));
    expect(screen.getByRole("alert")).toBeTruthy();
    await act(() => vi.advanceTimersByTimeAsync(10_000));
    expect(onSave).toHaveBeenCalledTimes(2);
    expect(screen.queryByRole("alert")).toBeNull();
    vi.useRealTimers();
  });
});
