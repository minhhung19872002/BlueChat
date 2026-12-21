import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const recap = vi.fn();
const get = vi.fn();
const requestAccess = vi.fn((_id: string) => Promise.resolve(true));
vi.mock("../../api/meetings", async (original) => ({
  ...(await original<typeof import("../../api/meetings")>()),
  meetingsApi: { recap: (id: string) => recap(id), get: (id: string) => get(id), deleteRecap: vi.fn(),
    recapAccessRequests: () => Promise.reject(new Error("organisers only")), requestRecapAccess: (id: string) => requestAccess(id) },
}));
vi.mock("../../api/client", () => ({ api: { chatFiles: () => Promise.resolve([]) } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { default: MeetingRecapPage } = await import("./MeetingRecapPage");
const { RecapDialog } = await import("./RecapDialog");

const page = (id: string) => render(<QueryClientProvider client={new QueryClient()}><MemoryRouter initialEntries={[`/meeting-recap/${id}?popout=1`]}>
  <Routes><Route path="/meeting-recap/:id" element={<MeetingRecapPage />} /></Routes></MemoryRouter></QueryClientProvider>);

describe("a meeting's recap in its own window (T-879)", () => {
  it("opens from the recap, and shows the same recap on its own page", async () => {
    recap.mockResolvedValue({ meetingId: "m1", title: "Weekly", conversationId: "chat-m1", chatMessages: 3, questions: 0, answeredQuestions: 0,
      canSeeAttendance: false, rooms: [], polls: [], notes: null });
    const open = vi.spyOn(window, "open").mockImplementation(() => null);
    const onClose = vi.fn();
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter>
      <RecapDialog meeting={{ id: "m1", title: "Weekly", conversationId: "chat-m1" } as never} onAttendance={vi.fn()} onClose={onClose} />
    </MemoryRouter></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("button", { name: "Open in new window" }));
    expect(open).toHaveBeenCalledWith(`${window.location.origin}/meeting-recap/m1?popout=1`, "bc-recap-m1", expect.stringContaining("popup"));
    expect(onClose).toHaveBeenCalled();
    cleanup();
    get.mockResolvedValue({ id: "m1", title: "Weekly", conversationId: "chat-m1" });
    page("m1");
    expect(await screen.findByRole("region", { name: "Recap · Weekly" })).toBeTruthy();
    expect(await screen.findByText(/3 messages/)).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Open in new window" })).toBeNull();
    open.mockRestore();
  });

  it("opens a recap shared with me although the meeting is not mine to see (T-881)", async () => {
    get.mockRejectedValue(new Error("not found"));
    recap.mockResolvedValue({ meetingId: "m3", title: "Retro", conversationId: "chat-m3", chatMessages: 1, questions: 0, answeredQuestions: 0,
      canSeeAttendance: false, rooms: [], polls: [], notes: null });
    page("m3");
    expect(await screen.findByRole("region", { name: "Recap · Retro" })).toBeTruthy();
  });

  it("says so when the meeting does not let me in", async () => {
    get.mockRejectedValue(new Error("forbidden"));
    recap.mockRejectedValue(new Error("not found"));
    page("m2");
    expect(await screen.findByText(/You don't have access to this recap/)).toBeTruthy();
    // "can request access" (T-882).
    fireEvent.click(screen.getByRole("button", { name: "Request access" }));
    expect(await screen.findByText(/Request sent/)).toBeTruthy();
    expect(requestAccess).toHaveBeenCalledWith("m2");
  });
});
