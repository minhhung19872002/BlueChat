import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const { searchApi } = vi.hoisted(() => ({ searchApi: { search: vi.fn(), chatWith: vi.fn() } }));
vi.mock("../../api/search", () => ({ searchApi }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });
const { default: SearchPage } = await import("./SearchPage");
function Where() { const location = useLocation(); return <p>at {location.pathname + location.search}</p>; }

const empty = { messages: [], people: [], teams: [], files: [] };

describe("search results page", () => {
  it("shows up to 50 of the kind chosen, with filters, and opens a hit where it is", async () => {
    searchApi.search.mockResolvedValue({ ...empty, messages: [{ messageId: "m1", conversationId: "c1", sequence: 3, teamId: null, channelId: null, postId: null,
      senderId: "u1", senderName: "Ann", text: "the plan", sentAt: "2026-12-06T08:00:00Z", place: "Plans" }] });
    render(<MemoryRouter initialEntries={["/search?q=plan"]}><Routes><Route path="/search" element={<SearchPage />} /><Route path="/chat" element={<Where />} /></Routes></MemoryRouter>);
    await waitFor(() => expect(searchApi.search).toHaveBeenCalledWith("plan", { scope: "messages", limit: 50 }));
    fireEvent.click(screen.getByLabelText("Mentions me"));
    await waitFor(() => expect(searchApi.search).toHaveBeenLastCalledWith("plan", { scope: "messages", limit: 50, mentionsMe: true }));
    searchApi.search.mockResolvedValue({ ...empty, people: [{ userId: "u2", displayName: "Planner Pat", email: null }] });
    fireEvent.click(screen.getByRole("tab", { name: /People/ }));
    await waitFor(() => expect(searchApi.search).toHaveBeenLastCalledWith("plan", expect.objectContaining({ scope: "people" })));
    expect(await screen.findByText("Planner Pat")).toBeTruthy();
    searchApi.search.mockResolvedValue({ ...empty, messages: [{ messageId: "m1", conversationId: "c1", sequence: 3, teamId: null, channelId: null, postId: null,
      senderId: "u1", senderName: "Ann", text: "the plan", sentAt: "2026-12-06T08:00:00Z", place: "Plans" }] });
    fireEvent.click(screen.getByRole("tab", { name: /Messages/ }));
    fireEvent.click(await screen.findByRole("button", { name: /the plan/ }));
    expect(await screen.findByText("at /chat?c=c1&s=3&m=m1")).toBeTruthy();
  });
});
