import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const { api } = vi.hoisted(() => ({ api: { conversations: vi.fn(), members: vi.fn() } }));
vi.mock("../../api/client", () => ({ api }));
vi.mock("../calls/peopleSearch", () => ({
  usePeopleSearch: (query: string) => query.length >= 2 ? [{ userId: "u-minh", displayName: "Minh Tran", email: null }] : [],
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); });
const { GroupChatResults } = await import("./GroupChatResults");
function Where() { const location = useLocation(); return <p>at {location.pathname + location.search}</p>; }

const chat = (id: string, type: number, title: string | null) => ({ id, type, title, hasLeft: false });

function show(words: string) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(<QueryClientProvider client={client}><MemoryRouter initialEntries={["/search"]}><Routes>
    <Route path="/search" element={<GroupChatResults words={words} />} /><Route path="/chat" element={<Where />} />
  </Routes></MemoryRouter></QueryClientProvider>);
}

describe("group chats among the search results (T-686)", () => {
  it("finds my group and meeting chats by name, ignoring accents, and opens one", async () => {
    api.conversations.mockResolvedValue([chat("g1", 1, "Kế hoạch quý I"), chat("m1", 3, "Họp kế hoạch"), chat("d1", 0, "Kế hoạch riêng"),
      chat("g2", 1, "Kho hàng")]);
    show("ke hoach");
    expect(await screen.findByRole("button", { name: "Kế hoạch quý I" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Họp kế hoạch" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Kế hoạch riêng" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Kho hàng" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Kế hoạch quý I" }));
    expect(await screen.findByText("at /chat?c=g1")).toBeTruthy();
  });

  it("narrows to the chats a chosen person is in, with or without words", async () => {
    api.conversations.mockResolvedValue([chat("g1", 1, "Plans"), chat("g2", 1, "Stock")]);
    api.members.mockImplementation((id: string) => Promise.resolve(id === "g2" ? [{ userId: "u-minh", displayName: "Minh Tran" }] : []));
    show("");
    fireEvent.change(screen.getByLabelText("Person"), { target: { value: "Mi" } });
    fireEvent.click(await screen.findByRole("button", { name: "Minh Tran" }));
    expect(await screen.findByRole("button", { name: "Stock" })).toBeTruthy();
    await waitFor(() => expect(screen.queryByRole("button", { name: "Plans" })).toBeNull());
    expect(api.members).toHaveBeenCalledWith("g1");
    fireEvent.click(screen.getByRole("button", { name: "Stop narrowing to Minh Tran" }));
    expect(screen.queryByRole("button", { name: "Stock" })).toBeNull();
  });
});
