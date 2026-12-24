import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const { searchApi } = vi.hoisted(() => ({ searchApi: { search: vi.fn(), chatWith: vi.fn() } }));
vi.mock("../../api/search", () => ({ searchApi }));
const { api } = vi.hoisted(() => ({ api: { teams: vi.fn(), conversations: vi.fn() } }));
vi.mock("../../api/client", () => ({ api }));
const { tus } = vi.hoisted(() => ({ tus: { previewUrl: vi.fn() } }));
vi.mock("../../api/filePreview", () => tus);
afterEach(() => { cleanup(); vi.clearAllMocks(); });
beforeEach(() => api.teams.mockResolvedValue([]));
const { default: SearchPage } = await import("./SearchPage");
function Where() { const location = useLocation(); return <p>at {location.pathname + location.search}</p>; }

const empty = { messages: [], people: [], teams: [], files: [] };

describe("search results page", () => {
  it("narrows messages to a team or channel and shows more on request", async () => {
    api.teams.mockResolvedValue([{ id: "t1", name: "Stock", channels: [{ id: "ch1", name: "Inbound" }, { id: "ch2", name: "Outbound" }] }]);
    const hit = (id: string) => ({ messageId: id, conversationId: "c1", sequence: 1, teamId: "t1", channelId: "ch2", postId: "p1",
      senderId: "u1", senderName: "Ann", text: `note ${id}`, sentAt: "2026-12-06T08:00:00Z", place: "Stock · Outbound" });
    searchApi.search.mockResolvedValue({ ...empty, messages: [hit("m1")], next: "cur1" });
    render(<MemoryRouter initialEntries={["/search?q=note"]}><Routes><Route path="/search" element={<SearchPage />} /></Routes></MemoryRouter>);
    fireEvent.change(await screen.findByRole("combobox"), { target: { value: "t1/ch2" } });
    await waitFor(() => expect(searchApi.search).toHaveBeenLastCalledWith("note", { scope: "messages", limit: 50, teamId: "t1", channelId: "ch2" }));
    searchApi.search.mockResolvedValue({ ...empty, messages: [hit("m2")], next: null });
    fireEvent.click(await screen.findByRole("button", { name: "Show more" }));
    await waitFor(() => expect(searchApi.search).toHaveBeenLastCalledWith("note", { scope: "messages", limit: 50, teamId: "t1", channelId: "ch2", cursor: "cur1" }));
    expect(await screen.findByText("note m2")).toBeTruthy();
    expect(screen.getByText("note m1")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Show more" })).toBeNull();
  });

  it("shows up to 50 of the kind chosen, with filters, and opens a hit where it is", async () => {
    searchApi.search.mockResolvedValue({ ...empty, messages: [{ messageId: "m1", conversationId: "c1", sequence: 3, teamId: null, channelId: null, postId: null,
      senderId: "u1", senderName: "Ann", text: "the plan", sentAt: "2026-12-06T08:00:00Z", place: "Plans" }] });
    render(<MemoryRouter initialEntries={["/search?q=plan"]}><Routes><Route path="/search" element={<SearchPage />} /><Route path="/chat" element={<Where />} /></Routes></MemoryRouter>);
    await waitFor(() => expect(searchApi.search).toHaveBeenCalledWith("plan", { scope: "messages", limit: 50 }));
    fireEvent.click(screen.getByLabelText("Mentions me"));
    await waitFor(() => expect(searchApi.search).toHaveBeenLastCalledWith("plan", { scope: "messages", limit: 50, mentionsMe: true }));
    // T-710: messages from apps and bots left out.
    fireEvent.click(screen.getByLabelText("Hide messages from apps and bots"));
    await waitFor(() => expect(searchApi.search).toHaveBeenLastCalledWith("plan", { scope: "messages", limit: 50, mentionsMe: true, hideApps: true }));
    fireEvent.click(screen.getByLabelText("Hide messages from apps and bots"));
    // T-579: from one day on.
    fireEvent.change(screen.getByLabelText("Sent from"), { target: { value: "2026-12-01" } });
    await waitFor(() => expect(searchApi.search).toHaveBeenLastCalledWith("plan",
      { scope: "messages", limit: 50, mentionsMe: true, after: new Date("2026-12-01T00:00:00").toISOString() }));
    fireEvent.change(screen.getByLabelText("Sent from"), { target: { value: "" } });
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

  it("does not say nothing was found before the kind just opened has answered, and drops a late page of the kind left (BUG-206)", async () => {
    const hit = (id: string) => ({ messageId: id, conversationId: "c1", sequence: 1, teamId: null, channelId: null, postId: null,
      senderId: "u1", senderName: "Ann", text: `note ${id}`, sentAt: "2026-12-06T08:00:00Z", place: "Plans" });
    searchApi.search.mockResolvedValue({ ...empty, messages: [hit("m1")], next: "cur1" });
    render(<MemoryRouter initialEntries={["/search?q=note"]}><Routes><Route path="/search" element={<SearchPage />} /></Routes></MemoryRouter>);
    let latePage: (found: unknown) => void = () => undefined;
    let people: (found: unknown) => void = () => undefined;
    const more = await screen.findByRole("button", { name: "Show more" });
    searchApi.search.mockReturnValue(new Promise((resolve) => { latePage = resolve; }));
    fireEvent.click(more);
    searchApi.search.mockReturnValue(new Promise((resolve) => { people = resolve; }));
    fireEvent.click(screen.getByRole("tab", { name: /People/ }));
    expect(await screen.findByRole("status")).toBeTruthy();
    expect(screen.queryByText("Nothing found.")).toBeNull();
    people({ ...empty, people: [{ userId: "u2", displayName: "Pat", email: null }] });
    expect(await screen.findByText("Pat")).toBeTruthy();
    latePage({ ...empty, messages: [hit("m2")], next: "cur2" });
    await waitFor(() => expect(screen.getByRole("tab", { name: /People/ }).textContent).toBe("People (1)"));
    expect(screen.queryByRole("status")).toBeNull();
  });

  it("shows file results as a list or a grid, kept on this device (T-690)", async () => {
    searchApi.search.mockResolvedValue({ ...empty, files: [{ fileId: "f1", name: "plan.pdf", size: 10, messageId: "m1", conversationId: "c1", sequence: 1,
      teamId: null, channelId: null, sentAt: "2026-12-06T08:00:00Z", place: "Plans" }] });
    render(<MemoryRouter initialEntries={["/search?q=plan&kind=files"]}><Routes><Route path="/search" element={<SearchPage />} /></Routes></MemoryRouter>);
    expect(await screen.findByRole("button", { name: /plan\.pdf/ })).toBeTruthy();
    const list = screen.getByRole("tabpanel");
    expect(list.classList.contains("is-grid")).toBe(false);
    fireEvent.click(screen.getByRole("radio", { name: "Grid view" }));
    expect(screen.getByRole("tabpanel").classList.contains("is-grid")).toBe(true);
    expect(localStorage.getItem("bc.search.files")).toBe("grid");
    fireEvent.click(screen.getByRole("radio", { name: "List view" }));
    expect(screen.getByRole("tabpanel").classList.contains("is-grid")).toBe(false);
    expect(localStorage.getItem("bc.search.files")).toBeNull();
  });

  it("shows an image's picture in the grid and the icon for other files (T-847)", async () => {
    tus.previewUrl.mockResolvedValue("blob:photo");
    const base = { messageId: "m1", conversationId: "c1", sequence: 1, teamId: null, channelId: null, sentAt: "2026-12-06T08:00:00Z", place: "Plans" };
    searchApi.search.mockResolvedValue({ ...empty, files: [
      { ...base, fileId: "img", name: "site.png", size: 2000, contentType: "image/png", inline: true },
      { ...base, fileId: "doc", name: "plan.pdf", size: 10, contentType: "application/pdf", inline: false, messageId: "m2" },
    ] });
    localStorage.setItem("bc.search.files", "grid");
    render(<MemoryRouter initialEntries={["/search?q=plan&kind=files"]}><Routes><Route path="/search" element={<SearchPage />} /></Routes></MemoryRouter>);
    const image = await screen.findByRole("button", { name: /site\.png/ });
    await waitFor(() => expect(image.querySelector("img")?.getAttribute("src")).toBe("blob:photo"));
    expect(tus.previewUrl).toHaveBeenCalledWith("img");
    expect(tus.previewUrl).not.toHaveBeenCalledWith("doc");
    expect(screen.getByRole("button", { name: /plan\.pdf/ }).querySelector("img")).toBeNull();
    localStorage.removeItem("bc.search.files");
  });

  it("searches channel post subjects and one group chat named by In: (T-709)", async () => {
    api.conversations.mockResolvedValue([{ id: "g1", type: 1, title: "Stock team" }, { id: "d1", type: 0, title: null }]);
    api.teams.mockResolvedValue([{ id: "t1", name: "Stock", channels: [{ id: "ch1", name: "Inbound" }] }]);
    searchApi.search.mockResolvedValue(empty);
    render(<MemoryRouter initialEntries={["/search?q=" + encodeURIComponent('Subject:budget In:"Stock team" counts')]}>
      <Routes><Route path="/search" element={<SearchPage />} /></Routes></MemoryRouter>);
    await waitFor(() => expect(searchApi.search).toHaveBeenLastCalledWith("counts", { scope: "messages", limit: 50, chatId: "g1", subject: "budget" }));
    expect((screen.getByRole("combobox") as HTMLSelectElement).selectedOptions[0]!.textContent).toBe("Stock team");
  });

  it("turns From:, In: and Sent: in the query into the filters (T-685)", async () => {
    api.teams.mockResolvedValue([{ id: "t1", name: "Stock", channels: [{ id: "ch1", name: "Inbound" }] }]);
    searchApi.search.mockImplementation((_q: string, filters: { scope: string }) =>
      Promise.resolve(filters.scope === "people" ? { ...empty, people: [{ userId: "u-lan", displayName: "Lan Pham", email: null }] } : empty));
    render(<MemoryRouter initialEntries={["/search?q=" + encodeURIComponent('"price list" From:Lan In:Inbound Sent:2026-12-01..2026-12-03')]}>
      <Routes><Route path="/search" element={<SearchPage />} /></Routes></MemoryRouter>);
    await waitFor(() => expect(searchApi.search).toHaveBeenLastCalledWith("price list", { scope: "messages", limit: 50, from: "u-lan",
      after: new Date("2026-12-01T00:00:00").toISOString(), before: new Date("2026-12-03T23:59:59.999").toISOString(), teamId: "t1", channelId: "ch1" }));
    expect(searchApi.search).toHaveBeenCalledWith("Lan", { scope: "people", limit: 1 });
    expect(screen.getByText(/Lan Pham/)).toBeTruthy();
  });
});
