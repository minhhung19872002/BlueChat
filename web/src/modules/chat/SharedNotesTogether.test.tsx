import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import type { ChannelNote, UserEvent } from "../../api/types";

const handlers = new Set<(event: UserEvent) => void>();
vi.mock("../../realtime/gateway", () => ({
  onEvent: (handler: (event: UserEvent) => void) => { handlers.add(handler); return () => handlers.delete(handler); },
}));
const { ApiError } = await import("../../api/client");
const { SharedNotesEditor } = await import("./SharedNotesEditor");
afterEach(() => { cleanup(); handlers.clear(); });

/** Puts text where the caret is, as the editor reads a paste. */
function type(box: Element, text: string) {
  const event = new Event("paste", { bubbles: true, cancelable: true }) as Event & { clipboardData: unknown };
  event.clipboardData = { files: [], types: ["text/plain"], getData: (kind: string) => (kind === "text/plain" ? text : "") };
  act(() => { box.dispatchEvent(event); });
}

describe("two people writing the same notes at once (T-1041)", () => {
  it("shows each the other's words while both write, and ends with one page of both", async () => {
    let kept: ChannelNote = { html: "<p>Agenda</p>", text: "", version: 1, updatedBy: null, updatedAt: null };
    const saves: string[] = [];
    // The server's rule: a save names the version it started from.
    const source = (who: string) => ({
      load: () => Promise.resolve(kept), people: () => Promise.resolve([]), tick: () => Promise.resolve(kept), changed: () => true,
      save: (html: string, version: number) => {
        if (version !== kept.version) return Promise.reject(new ApiError(409, "note_changed", "Changed"));
        kept = { ...kept, html, version: version + 1 };
        saves.push(who);
        return Promise.resolve(kept);
      },
    });
    const [ofA, ofB] = [source("a"), source("b")];
    render(<><section aria-label="A"><SharedNotesEditor source={ofA} label="Notes" canEdit nameOf={() => ""} /></section>
      <section aria-label="B"><SharedNotesEditor source={ofB} label="Notes" canEdit nameOf={() => ""} /></section></>);
    const [a, b] = [within(screen.getByRole("region", { name: "A" })), within(screen.getByRole("region", { name: "B" }))];
    for (const person of [a, b]) fireEvent.click(await person.findByRole("button", { name: "Edit the note" }));
    const [boxA, boxB] = [await a.findByRole("textbox"), await b.findByRole("textbox")];
    type(boxA, "Budget ");
    type(boxB, "Hiring ");
    await waitFor(() => expect(saves).toEqual(expect.arrayContaining(["a", "b"])), { timeout: 8000 });
    // Told of a change, the other takes it into the text being written.
    await act(async () => handlers.forEach((handler) => handler({} as UserEvent)));
    await waitFor(() => { for (const box of [boxA, boxB]) for (const word of ["Budget", "Hiring", "Agenda"]) expect(box.textContent).toContain(word); });
    expect(boxA.textContent).toBe(boxB.textContent);
    // What I type next is where my caret was, not after theirs.
    type(boxA, "2027 ");
    expect(boxA.textContent).toContain("Budget 2027 ");
    for (const person of [a, b]) {
      fireEvent.click(person.getByRole("button", { name: "Done" }));
      await waitFor(() => expect(person.queryByRole("textbox")).toBeNull());
    }
    for (const word of ["Budget 2027", "Hiring", "Agenda"]) expect(kept.html).toContain(word);
  }, 20000);
});
