import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ApiError } from "../api/client";

vi.mock("react-i18next", async (original) => ({ ...await original<object>(), useTranslation: () => ({ t: (key: string, values?: { names?: string }) => values?.names ? `${key}:${values.names}` : key, i18n: { language: "en" } }) }));
const { guestChat, guestSend } = vi.hoisted(() => ({ guestChat: vi.fn(), guestSend: vi.fn() }));
vi.mock("../api/guest", () => ({ guestChat, guestSend }));
const outside = vi.hoisted(() => ({ chat: vi.fn(), say: vi.fn() }));
vi.mock("../api/externalMeetings", () => ({ externalMeetingsApi: outside }));
const { GuestChat } = await import("./GuestChat");

const message = (id: string, sequence: number, text: string, more = {}) => ({ id, sequence, senderName: "Olga", mine: false, guest: false, text, files: [],
  sentAt: "2026-12-27T05:00:00Z", edited: false, deleted: false, ...more });
const calls = () => ({ onClose: vi.fn(), onNews: vi.fn(), onOff: vi.fn() });

beforeEach(() => { vi.useFakeTimers(); });
afterEach(() => { cleanup(); vi.useRealTimers(); vi.resetAllMocks(); });
const settle = (ms = 0) => act(async () => { await vi.advanceTimersByTimeAsync(ms); });

describe("a guest's meeting chat (T-1001)", () => {
  it("asks for what is new, shows an edit in place and marks other guests as people without an account", async () => {
    guestChat.mockResolvedValueOnce({ messages: [message("1", 1, "Hello"), message("2", 2, "Hi", { senderName: "Kim", guest: true }), message("3", 3, "", { files: ["plan.pdf"] })], cursor: 7 })
      .mockResolvedValue({ messages: [message("1", 1, "Hello all", { edited: true })], cursor: 8 });
    render(<GuestChat code="abc" callId="c1" open {...calls()} />);
    await settle();
    expect(screen.getByText("Hello")).toBeTruthy();
    expect(screen.getAllByText("chat.noAccount")).toHaveLength(1);
    expect(screen.getByText("guest.chatFiles:plan.pdf")).toBeTruthy();
    await settle(3_000);
    expect(guestChat).toHaveBeenLastCalledWith("abc", "c1", 7);
    expect(screen.queryByText("Hello")).toBeNull();
    expect(screen.getAllByRole("listitem")[0]?.textContent).toContain("Hello all");
  });

  it("goes through the meeting's organisation for someone of another one (T-1015)", async () => {
    outside.chat.mockResolvedValue({ messages: [message("1", 1, "Welcome")], cursor: 4 });
    outside.say.mockResolvedValue(message("2", 2, "Thanks", { mine: true }));
    render(<GuestChat hostId="north" callId="c1" open {...calls()} />);
    await settle();
    expect(screen.getByText("Welcome")).toBeTruthy();
    fireEvent.change(screen.getByRole("textbox"), { target: { value: "Thanks" } });
    fireEvent.click(screen.getByRole("button", { name: "call.lobbyChatSend" }));
    await settle();
    expect(outside.say).toHaveBeenCalledWith("north", "calls/c1", expect.any(String), "Thanks");
    expect(screen.getByText("Thanks")).toBeTruthy();
    await settle(3_000);
    expect(outside.chat).toHaveBeenLastCalledWith("north", "calls/c1", 4);
    expect(guestChat).not.toHaveBeenCalled();
  });

  it("marks news while closed, and tells when the chat was taken away", async () => {
    guestChat.mockResolvedValueOnce({ messages: [message("1", 1, "Hello")], cursor: 1 }).mockRejectedValue(new ApiError(403, "meeting_chat_off", "Chat is off"));
    const told = calls();
    render(<GuestChat code="abc" callId="c1" open={false} {...told} />);
    await settle();
    expect(told.onNews).toHaveBeenCalledTimes(1);
    expect(screen.queryByRole("complementary")).toBeNull();
    await settle(10_000);
    expect(told.onOff).toHaveBeenCalledTimes(1);
    await settle(30_000);
    expect(guestChat).toHaveBeenCalledTimes(2);
  });

  it("gives back a message that could not be sent and sends it again under the same id", async () => {
    guestChat.mockResolvedValue({ messages: [], cursor: 0 });
    guestSend.mockRejectedValueOnce(new ApiError(429, "rate_limited", "Too many requests")).mockResolvedValue(message("9", 9, "Good morning", { mine: true, guest: true }));
    render(<GuestChat code="abc" callId="c1" open {...calls()} />);
    await settle();
    const box = screen.getByRole("textbox") as HTMLInputElement;
    expect(box.placeholder).toBe("call.chatWrite");
    fireEvent.change(box, { target: { value: " Good morning " } });
    fireEvent.click(screen.getByRole("button", { name: "call.lobbyChatSend" }));
    await settle();
    expect(screen.getByRole("alert").textContent).toBe("Too many requests");
    expect(box.value).toBe("Good morning");
    fireEvent.click(screen.getByRole("button", { name: "call.lobbyChatSend" }));
    await settle();
    expect(guestSend.mock.calls[1]?.[2]).toBe(guestSend.mock.calls[0]?.[2]);
    expect(screen.getByRole("listitem").textContent).toContain("Good morning");
    expect(box.value).toBe("");
  });
});
