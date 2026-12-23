import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
const { callsApi } = vi.hoisted(() => ({ callsApi: { lobbyMessages: vi.fn(), sendLobbyMessage: vi.fn() } }));
vi.mock("../api/calls", () => ({ callsApi }));
const { handlers } = vi.hoisted(() => ({ handlers: new Set<(event: { type: string; payload: unknown }) => void>() }));
vi.mock("../realtime/gateway", () => ({ onEvent: (handler: (event: { type: string; payload: unknown }) => void) => { handlers.add(handler); return () => handlers.delete(handler); } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); handlers.clear(); });
const { LobbyArrivals, LobbyChat } = await import("./LobbyChat");

const message = (id: string, text: string) => ({ id, senderId: "o", senderName: "Olga", text, sentAt: "2026-12-16T05:00:00Z" });
const emit = (callId: string, payload: object) => act(() => handlers.forEach((handler) => handler({ type: "call.lobbyMessage", payload: { callId, ...payload } })));

describe("lobby chat (T-711)", () => {
  it("lets the organiser write to the people waiting", async () => {
    callsApi.lobbyMessages.mockResolvedValue([message("1", "Five more minutes.")]);
    callsApi.sendLobbyMessage.mockResolvedValue(message("2", "Bring your ID."));
    render(<LobbyChat callId="c1" canSend />);
    expect(await screen.findByText("Five more minutes.")).toBeTruthy();
    fireEvent.change(screen.getByRole("textbox", { name: "call.lobbyChatInput" }), { target: { value: " Bring your ID. " } });
    fireEvent.click(screen.getByRole("button", { name: "call.lobbyChatSend" }));
    expect(callsApi.sendLobbyMessage).toHaveBeenCalledWith("c1", "Bring your ID.");
    expect(await screen.findByText("Bring your ID.")).toBeTruthy();
    // The same message back as an event is shown once.
    emit("c1", { message: message("2", "Bring your ID.") });
    expect(screen.getAllByText("Bring your ID.")).toHaveLength(1);
  });

  it("keeps what is typed while a message goes, and gives back one that could not be sent (BUG-175)", async () => {
    callsApi.lobbyMessages.mockResolvedValue([]);
    let refuse: () => void = () => undefined;
    callsApi.sendLobbyMessage.mockReturnValue(new Promise((_, reject) => { refuse = () => reject(new Error("offline")); }));
    render(<LobbyChat callId="c1" canSend />);
    const box = screen.getByRole("textbox", { name: "call.lobbyChatInput" }) as HTMLInputElement;
    fireEvent.change(box, { target: { value: "one" } });
    fireEvent.click(screen.getByRole("button", { name: "call.lobbyChatSend" }));
    expect(box.value).toBe("");
    fireEvent.change(box, { target: { value: "two" } });
    refuse();
    expect(await screen.findByRole("alert")).toBeTruthy();
    expect(box.value).toBe("one two");
  });

  it("only shows those waiting what arrives, with nowhere to write", async () => {
    callsApi.lobbyMessages.mockResolvedValue([]);
    render(<LobbyChat callId="c1" canSend={false} />);
    expect(await screen.findByText("call.lobbyChatNone")).toBeTruthy();
    expect(screen.queryByRole("textbox")).toBeNull();
    emit("other", { message: message("9", "Not for you") });
    emit("c1", { message: message("3", "Thanks for waiting.") });
    expect(screen.getByText("Thanks for waiting.")).toBeTruthy();
    expect(screen.queryByText("Not for you")).toBeNull();
  });

  it("opens the pane on the waiting screen when the organisers write", async () => {
    const onArrive = vi.fn();
    render(<LobbyArrivals callId="c1" onArrive={onArrive} />);
    emit("c2", {});
    expect(onArrive).not.toHaveBeenCalled();
    emit("c1", { message: message("4", "Hi") });
    await waitFor(() => expect(onArrive).toHaveBeenCalledTimes(1));
  });
});
