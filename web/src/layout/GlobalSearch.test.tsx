import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { createRef } from "react";
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import { GlobalSearch, type GlobalSearchHandle } from "./GlobalSearch";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
const { searchApi } = vi.hoisted(() => ({ searchApi: { search: vi.fn(), chatWith: vi.fn(), quickMessage: vi.fn() } }));
vi.mock("../api/search", () => ({ searchApi }));
const { chooseStatus } = vi.hoisted(() => ({ chooseStatus: vi.fn().mockResolvedValue(undefined) }));
vi.mock("../presence/StatusMenu", () => ({ chooseStatus }));
vi.mock("../api/presence", () => ({ Availability: { Available: 0, Busy: 1, DoNotDisturb: 2, BeRightBack: 3, Away: 4, Offline: 5 }, WorkLocation: { Office: 1, Remote: 2 } }));
afterEach(cleanup);

function Where() { const location = useLocation(); return <p>at {location.pathname + location.search}</p>; }

describe("global search", () => {
  it("suggests each kind while typing and opens a message in its chat", async () => {
    searchApi.search.mockResolvedValue({
      messages: [{ messageId: "m1", conversationId: "c1", sequence: 4, teamId: null, channelId: null, postId: null, senderId: "u1", senderName: "Ann", text: "kế hoạch", sentAt: "2026-11-30T00:00:00Z", place: "Kế toán" }],
      people: [{ userId: "u2", displayName: "Ben", email: null }], teams: [], files: [],
    });
    render(<MemoryRouter initialEntries={["/activity"]}><GlobalSearch /><Routes><Route path="*" element={<Where />} /></Routes></MemoryRouter>);
    fireEvent.change(screen.getByRole("searchbox", { name: "search.label" }), { target: { value: "ke hoach" } });
    await waitFor(() => expect(searchApi.search).toHaveBeenCalledWith("ke hoach", {}));
    expect(await screen.findByText("Ben")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: /Ann/ }));
    expect(await screen.findByText("at /chat?c=c1&s=4&m=m1")).toBeTruthy();
  });

  it("searches mentions of the user with no words", async () => {
    searchApi.search.mockResolvedValue({ messages: [], people: [], teams: [], files: [] });
    render(<MemoryRouter><GlobalSearch /></MemoryRouter>);
    fireEvent.change(screen.getByRole("searchbox", { name: "search.label" }), { target: { value: "ab" } });
    fireEvent.click(await screen.findByRole("button", { name: "search.filter.mentions" }));
    fireEvent.change(screen.getByRole("searchbox", { name: "search.label" }), { target: { value: "" } });
    await waitFor(() => expect(searchApi.search).toHaveBeenLastCalledWith("", { mentionsMe: true, scope: "messages" }));
  });

  it("narrows to messages from a person found and to a recent period", async () => {
    searchApi.search.mockResolvedValue({ messages: [], people: [{ userId: "u2", displayName: "Ben", email: null }], teams: [], files: [] });
    render(<MemoryRouter><GlobalSearch /></MemoryRouter>);
    fireEvent.change(screen.getByRole("searchbox", { name: "search.label" }), { target: { value: "ben" } });
    fireEvent.click(await screen.findByRole("button", { name: "search.messagesFrom" }));
    await waitFor(() => expect(searchApi.search).toHaveBeenLastCalledWith("", { from: "u2", scope: "messages" }));
    fireEvent.change(screen.getByLabelText("search.period"), { target: { value: "week" } });
    await waitFor(() => expect(searchApi.search).toHaveBeenLastCalledWith("", expect.objectContaining({ from: "u2", after: expect.any(String) })));
    const after = new Date((searchApi.search.mock.lastCall![1] as { after: string }).after).getTime();
    expect(Math.round((Date.now() - after) / 86_400_000)).toBe(7);
    fireEvent.click(screen.getByRole("button", { name: "search.fromClear" }));
    await waitFor(() => expect(searchApi.search).toHaveBeenLastCalledWith("", { after: expect.any(String) }));
  });

  it("runs the search box commands: a status, and /goto a channel", async () => {
    searchApi.search.mockResolvedValue({ messages: [], people: [], files: [], teams: [{ teamId: "t1", teamName: "Sales", channelId: "c1", channelName: "Leads" }] });
    render(<MemoryRouter initialEntries={["/activity"]}><GlobalSearch /><Routes><Route path="*" element={<Where />} /></Routes></MemoryRouter>);
    const box = screen.getByRole("searchbox", { name: "search.label" });
    fireEvent.change(box, { target: { value: "/b" } });
    expect(screen.getByRole("button", { name: /\/busy/ })).toBeTruthy();
    expect(screen.getByRole("button", { name: /\/brb/ })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: /\/busy/ }));
    expect(chooseStatus).toHaveBeenCalledWith(1);
    fireEvent.change(box, { target: { value: "/goto lead" } });
    await waitFor(() => expect(searchApi.search).toHaveBeenCalledWith("lead", {}));
    fireEvent.click(await screen.findByRole("button", { name: /Leads/ }));
    expect(await screen.findByText("at /teams?team=t1&channel=c1")).toBeTruthy();
  });

  it("looks for /goto places by name whatever filter a search left on (BUG-108)", async () => {
    searchApi.search.mockResolvedValue({ messages: [], people: [], files: [], teams: [{ teamId: "t1", teamName: "Sales", channelId: null, channelName: null }] });
    render(<MemoryRouter><GlobalSearch /></MemoryRouter>);
    const box = screen.getByRole("searchbox", { name: "search.label" });
    fireEvent.change(box, { target: { value: "ab" } });
    fireEvent.click(await screen.findByRole("button", { name: "search.filter.mentions" }));
    fireEvent.change(box, { target: { value: "/goto sales" } });
    await waitFor(() => expect(searchApi.search).toHaveBeenLastCalledWith("sales", {}));
    expect(await screen.findByRole("button", { name: /Sales/ })).toBeTruthy();
  });

  it("opens with text typed when started from elsewhere, as /goto from the composer (T-114)", () => {
    const handle = createRef<GlobalSearchHandle>();
    render(<MemoryRouter><GlobalSearch ref={handle} /></MemoryRouter>);
    act(() => handle.current!.start("/goto "));
    const box = screen.getByRole("searchbox", { name: "search.label" }) as HTMLInputElement;
    expect(box.value).toBe("/goto ");
    expect(document.activeElement).toBe(box);
  });

  it("sends a quick message with /chat without leaving the page (T-114)", async () => {
    searchApi.search.mockResolvedValue({ messages: [], people: [{ userId: "u2", displayName: "Ben", email: null }], files: [], teams: [] });
    searchApi.chatWith.mockResolvedValue({ id: "c9" });
    searchApi.quickMessage.mockResolvedValue({ id: "m1", sequence: 1 });
    render(<MemoryRouter initialEntries={["/activity"]}><GlobalSearch /><Routes><Route path="*" element={<Where />} /></Routes></MemoryRouter>);
    fireEvent.change(screen.getByRole("searchbox", { name: "search.label" }), { target: { value: "/chat ben" } });
    fireEvent.click(await screen.findByRole("button", { name: /Ben/ }));
    fireEvent.change(screen.getByRole("textbox", { name: "search.command.quickMessage" }), { target: { value: "ra họp nhé" } });
    fireEvent.click(screen.getByRole("button", { name: "search.command.quickSend" }));
    await waitFor(() => expect(searchApi.quickMessage).toHaveBeenCalledWith("c9", "ra họp nhé"));
    expect(searchApi.chatWith).toHaveBeenCalledWith("u2");
    expect(await screen.findByRole("status")).toBeTruthy();
    expect(screen.getByText("at /activity")).toBeTruthy();
  });
});
