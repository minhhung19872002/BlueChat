import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, render, screen } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

vi.mock("../../realtime/gateway", () => ({ onEvent: () => () => undefined }));
vi.mock("../chat/RichEditor", () => import("../chat/richEditorStub"));
const notes = vi.fn();
const get = vi.fn();
vi.mock("../../api/meetings", async (original) => ({
  ...(await original<typeof import("../../api/meetings")>()),
  meetingsApi: { notePeople: () => Promise.resolve([]), notes: (id: string) => notes(id), saveNotes: vi.fn(), get: (id: string) => get(id) },
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { default: MeetingNotesPage } = await import("./MeetingNotesPage");

describe("a meeting's notes in their own window (T-702)", () => {
  it("shows the meeting's shared notes under its title", async () => {
    get.mockResolvedValue({ id: "m1", title: "Planning" });
    notes.mockResolvedValue({ html: "<p>Agenda: budget</p>", text: "Agenda: budget", version: 1, updatedBy: null, updatedAt: null });
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter initialEntries={["/meeting-notes/m1?popout=1"]}>
      <Routes><Route path="/meeting-notes/:id" element={<MeetingNotesPage />} /></Routes></MemoryRouter></QueryClientProvider>);
    expect(await screen.findByRole("heading", { name: "Notes: Planning" })).toBeTruthy();
    expect(await screen.findByText("Agenda: budget")).toBeTruthy();
    expect(notes).toHaveBeenCalledWith("m1");
  });
});
