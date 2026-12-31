import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { forwardRef } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { activityTarget } from "../../api/activityTarget";
import { ActivityKind, type ChannelNote } from "../../api/types";

const handlers = new Set<(event: { type: string; payload: unknown }) => void>();
vi.mock("../../realtime/gateway", () => ({
  onEvent: (handler: (event: { type: string; payload: unknown }) => void) => { handlers.add(handler); return () => handlers.delete(handler); },
}));
vi.mock("./RichEditor", () => ({
  RichEditor: forwardRef(function Editor({ label, initialHtml, onChange }: { label: string; initialHtml: string; onChange: (html: string) => void }, _ref) {
    return <textarea aria-label={label} defaultValue={initialHtml} onChange={(event) => onChange(event.target.value)} />;
  }),
}));
const { api } = vi.hoisted(() => ({ api: { chatNotes: vi.fn(), saveChatNotes: vi.fn(), chatNotePeople: vi.fn(), checkChatNoteItem: vi.fn() } }));
vi.mock("../../api/client", async (original) => ({ ...(await original<typeof import("../../api/client")>()), api }));
afterEach(() => { cleanup(); vi.clearAllMocks(); handlers.clear(); });

const { ChatNotesPane } = await import("./ChatNotesPane");
const note = (html: string, version: number): ChannelNote => ({ html, text: html, version, updatedBy: "ben", updatedAt: "2026-12-28T01:00:00Z" });
const pane = (canEdit = true, id = "c1") => <ChatNotesPane key={id} conversationId={id} canEdit={canEdit} nameOf={(who) => who === "ben" ? "Ben" : ""} onClose={() => undefined} />;

describe("a group chat's notes (T-1023)", () => {
  it("shows the page, saves what is written and reloads when someone else saves", async () => {
    api.chatNotes.mockResolvedValue(note("<p>Plan</p>", 1));
    api.chatNotePeople.mockResolvedValue([]);
    api.saveChatNotes.mockResolvedValue(note("<p>Plan B</p>", 2));
    render(pane());
    expect(await screen.findByText("Plan")).toBeTruthy();
    expect(screen.getByText(/Last saved by Ben/)).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Edit the note" }));
    fireEvent.change(screen.getByRole("textbox", { name: "Chat notes" }), { target: { value: "<p>Plan B</p>" } });
    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    expect(await screen.findByText("Plan B")).toBeTruthy();
    expect(api.saveChatNotes).toHaveBeenCalledWith("c1", "<p>Plan B</p>", 1);
    api.chatNotes.mockResolvedValue(note("<p>Plan C</p>", 3));
    act(() => handlers.forEach((handler) => handler({ type: "chat.notes", payload: { conversationId: "other" } })));
    expect(api.chatNotes).toHaveBeenCalledTimes(1);
    act(() => handlers.forEach((handler) => handler({ type: "chat.notes", payload: { conversationId: "c1" } })));
    expect(await screen.findByText("Plan C")).toBeTruthy();
  });

  it("saves the text being written when another chat opens, once, and nothing when nothing was written", async () => {
    api.chatNotes.mockResolvedValue(note("<p>Plan</p>", 1));
    api.chatNotePeople.mockResolvedValue([]);
    api.saveChatNotes.mockResolvedValue(note("<p>Half</p>", 2));
    const view = render(pane());
    fireEvent.click(await screen.findByRole("button", { name: "Edit the note" }));
    fireEvent.change(screen.getByRole("textbox", { name: "Chat notes" }), { target: { value: "<p>Half</p>" } });
    view.rerender(pane(true, "c2"));
    await waitFor(() => expect(api.saveChatNotes).toHaveBeenCalledWith("c1", "<p>Half</p>", 1));
    fireEvent.click(await screen.findByRole("button", { name: "Edit the note" }));
    view.unmount();
    expect(api.saveChatNotes).toHaveBeenCalledTimes(1);
  });

  it("saves the text being written when the page itself goes away, and has the browser ask when it is too long for that (BUG-375)", async () => {
    api.chatNotes.mockResolvedValue(note("<p>Plan</p>", 1));
    api.chatNotePeople.mockResolvedValue([]);
    api.saveChatNotes.mockResolvedValue(note("<p>Half</p>", 2));
    const asks = () => !window.dispatchEvent(new Event("beforeunload", { cancelable: true }));
    render(pane());
    fireEvent.click(await screen.findByRole("button", { name: "Edit the note" }));
    const box = screen.getByRole("textbox", { name: "Chat notes" });
    window.dispatchEvent(new Event("pagehide"));
    expect(api.saveChatNotes).not.toHaveBeenCalled();
    fireEvent.change(box, { target: { value: "<p>Half</p>" } });
    expect(asks()).toBe(false);
    window.dispatchEvent(new Event("pagehide"));
    expect(api.saveChatNotes).toHaveBeenCalledWith("c1", "<p>Half</p>", 1);
    window.dispatchEvent(new Event("pageshow"));
    fireEvent.change(box, { target: { value: `<p>${"ghi chú ".repeat(6000)}</p>` } });
    expect(asks()).toBe(true);
    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    await waitFor(() => expect(asks()).toBe(false));
    expect(api.saveChatNotes).toHaveBeenCalledTimes(2);
    window.dispatchEvent(new Event("pagehide"));
    expect(api.saveChatNotes).toHaveBeenCalledTimes(2);
    window.dispatchEvent(new Event("pageshow"));
  });

  it("only reads for a guest", async () => {
    api.chatNotes.mockResolvedValue(note("<p>Plan</p>", 1));
    api.chatNotePeople.mockResolvedValue([]);
    render(pane(false));
    expect(await screen.findByText("Plan")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Edit the note" })).toBeNull();
  });

  it("opens from the entry of someone mentioned in them", () => {
    expect(activityTarget({ kind: ActivityKind.Mention, conversationId: "c1", messageId: null })).toBe("/chat?c=c1&notes=1");
    expect(activityTarget({ kind: ActivityKind.Mention, conversationId: "c1", messageId: "m1", sequence: 4 })).toBe("/chat?c=c1&s=4&m=m1");
  });
});
