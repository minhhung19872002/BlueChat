import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { heldFiles, holdFiles } from "../chat/heldFiles";
import { forgetNewChat, keptNewChat, NEW_CHAT } from "../chat/newChat";
import SharePage from "./SharePage";

const { api, shared, me } = vi.hoisted(() => ({
  api: { selfConversation: vi.fn(), conversations: vi.fn(), drafts: vi.fn(), saveDraft: vi.fn(), sendMessage: vi.fn() },
  shared: { readShared: vi.fn(), dropShared: vi.fn() }, me: { current: {} as Record<string, unknown> },
}));
vi.mock("../../api/client", () => ({ api }));
vi.mock("./shared", () => shared);
vi.mock("../../store/session", () => ({ useSession: (pick: (state: unknown) => unknown) => pick({ me: me.current }) }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));

const file = new File(["abc"], "plan.pdf", { type: "application/pdf" });
beforeEach(() => {
  vi.clearAllMocks();
  me.current = {};
  api.selfConversation.mockResolvedValue({ id: "self" });
  api.conversations.mockResolvedValue([{ id: "self", type: 2, title: null }, { id: "an", type: 0, title: "Ấn" }, { id: "out", type: 0, title: "Outside", external: true }, { id: "left", type: 1, title: "Left", hasLeft: true },
    { id: "asks", type: 0, title: "Asks", externalState: 1 }, { id: "thread", type: 4, title: "Thread" }]);
  api.drafts.mockResolvedValue([]);
  api.saveDraft.mockResolvedValue({});
  shared.readShared.mockResolvedValue({ id: "x", text: "Look\n<b>", files: [file], left: 0 });
  shared.dropShared.mockResolvedValue(undefined);
});
afterEach(() => { cleanup(); forgetNewChat(); holdFiles("an", [], []); });
function Where() { return <p>at {useLocation().pathname + useLocation().search}</p>; }
const show = (at = "/share?id=x") => render(<QueryClientProvider client={new QueryClient()}><MemoryRouter initialEntries={[at]}><Routes>
  <Route path="/share" element={<SharePage />} /><Route path="/chat" element={<Where />} /></Routes></MemoryRouter></QueryClientProvider>);
const names = () => screen.getAllByRole("listitem").filter((one) => one.querySelector("button")).map((one) => one.textContent);

describe("sharing from the phone into a chat (T-996)", () => {
  it("puts it in the chosen chat's message box, sends nothing, and deletes the share", async () => {
    show();
    await screen.findByRole("button", { name: "Ấn" });
    expect(names()).toEqual(["chat.self", "Ấn"]); // not to chats that cannot take it: left, a request, a file to another organisation
    fireEvent.change(screen.getByRole("searchbox"), { target: { value: "an" } });
    expect(names()).toEqual(["Ấn"]);
    expect(api.saveDraft).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Ấn" }));
    await screen.findByText("at /chat?c=an");
    expect(api.saveDraft).toHaveBeenCalledWith("an", "Look\n<b>", null, 0, "<p>Look</p><p>&lt;b&gt;</p>", expect.any(Number));
    expect(heldFiles("an").files).toEqual([file]);
    expect(shared.dropShared).toHaveBeenCalledWith("x");
    expect(api.sendMessage).not.toHaveBeenCalled();
  });

  it("can start a new chat with it, or be cancelled, which deletes it too", async () => {
    show();
    fireEvent.click(await screen.findByRole("button", { name: "people.newChat" }));
    await screen.findByText("at /chat?new=1");
    expect(keptNewChat().typed.text).toBe("Look\n<b>");
    expect(heldFiles(NEW_CHAT).files).toEqual([file]);
    cleanup();
    show();
    fireEvent.click(await screen.findByRole("button", { name: "share.cancel" }));
    await screen.findByText("at /chat");
    expect(shared.dropShared).toHaveBeenCalledTimes(2);
  });

  it("keeps the share when the chat did not take it", async () => {
    api.saveDraft.mockRejectedValue(new Error("offline"));
    show();
    fireEvent.click(await screen.findByRole("button", { name: "Ấn" }));
    await screen.findByText("share.notReady");
    expect(shared.dropShared).not.toHaveBeenCalled();
    expect(heldFiles("an").files).toEqual([]);
  });

  it("offers only the chat with oneself when chat is off, and says when there is nothing or too much", async () => {
    me.current = { chat: false };
    show();
    await screen.findByRole("button", { name: "chat.self" });
    expect(names()).toEqual(["chat.self"]);
    expect(screen.queryByRole("button", { name: "people.newChat" })).toBeNull();
    cleanup();
    shared.readShared.mockResolvedValue(null);
    show();
    expect(await screen.findByText("share.gone")).toBeTruthy();
    cleanup();
    show("/share?problem=size");
    await waitFor(() => expect(screen.getByRole("alert").textContent).toBe("share.tooLarge"));
  });
});
