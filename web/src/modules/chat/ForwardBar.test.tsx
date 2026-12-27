import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ForwardBar } from "./ForwardBar";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }), initReactI18next: { type: "3rdParty", init: () => undefined } }));
const api = vi.hoisted(() => ({ people: vi.fn(), directConversation: vi.fn(), groupConversation: vi.fn() }));
vi.mock("../../api/client", async (original) => ({ ...(await original<object>()), api }));

const person = (userId: string, displayName: string) => ({ userId, displayName, email: `${userId}@acme.test` });
const pick = async (name: string) => {
  fireEvent.change(screen.getByRole("textbox", { name: "people.search" }), { target: { value: name } });
  fireEvent.click(await screen.findByRole("button", { name: new RegExp(name) }));
};

describe("Forwarding to people by name (T-1012)", () => {
  afterEach(cleanup);
  beforeEach(() => {
    vi.clearAllMocks();
    api.people.mockImplementation((query: string) => Promise.resolve([person("lan", "Lan"), person("minh", "Minh")].filter((p) => p.displayName === query)));
    api.directConversation.mockResolvedValue({ id: "direct" });
    api.groupConversation.mockResolvedValue({ id: "group" });
  });

  it("sends to the chat with one person, and to one new group chat with several, also when tried again", async () => {
    const onSend = vi.fn().mockResolvedValue(undefined);
    render(<ForwardBar count={1} targets={[{ id: "c1", title: "Sales" }]} onSend={onSend} onCancel={() => undefined} />);
    const send = screen.getByRole("button", { name: "chat.forwardSend" });
    fireEvent.change(screen.getByRole("combobox", { name: "chat.forwardTo" }), { target: { value: "people" } });
    expect(send).toHaveProperty("disabled", true);
    await pick("Lan");
    fireEvent.click(send);
    await waitFor(() => expect(onSend).toHaveBeenLastCalledWith("direct", ""));
    await waitFor(() => expect(send).toHaveProperty("disabled", false));

    await pick("Minh");
    onSend.mockRejectedValueOnce(new Error("offline"));
    fireEvent.click(send);
    expect(await screen.findByText("chat.forwardFailed")).toBeTruthy();
    fireEvent.click(send);
    await waitFor(() => expect(onSend).toHaveBeenCalledTimes(3));
    expect(onSend).toHaveBeenLastCalledWith("group", "");
    expect(api.groupConversation).toHaveBeenCalledExactlyOnceWith("", ["lan", "minh"]);
  });

  it("starts with people where there is no other chat or channel", () => {
    render(<ForwardBar count={1} targets={[]} onSend={vi.fn()} onCancel={() => undefined} />);
    expect(screen.getByRole("textbox", { name: "people.search" })).toBeTruthy();
  });
});
