import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const history = vi.fn(() => Promise.resolve([{ id: "p1", badge: "idea", senderId: "a", senderName: "Ann", recipients: [{ userId: "me", displayName: "Me" }],
  note: "Nice fix", at: "2026-12-01T09:00:00Z", conversationId: "c", messageId: "m", teamId: null, channelId: null }]));
vi.mock("../../api/praise", async (original) => ({ ...(await original<typeof import("../../api/praise")>()), praiseApi: { history: () => history() } }));
Object.defineProperty(window, "matchMedia", { writable: true, value: () => ({ matches: false, addListener: () => undefined, removeListener: () => undefined,
  addEventListener: () => undefined, removeEventListener: () => undefined }) });
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { PraiseDialog } = await import("./PraiseDialog");

const show = (onSend: (praise: unknown, id: string) => Promise<unknown>, people = [{ userId: "b", displayName: "Ben" }, { userId: "c", displayName: "Cat" }]) =>
  render(<QueryClientProvider client={new QueryClient()}><PraiseDialog open people={people} onSend={onSend} onClose={() => undefined} /></QueryClientProvider>);

describe("praise dialog (T-537)", () => {
  it("sends a badge to the people chosen with a note, once both are chosen", async () => {
    const onSend = vi.fn((_praise: unknown, _id: string) => Promise.resolve());
    show(onSend);
    const send = screen.getByRole("button", { name: "Send praise" });
    expect((send as HTMLButtonElement).disabled).toBe(true);
    fireEvent.click(screen.getByLabelText(/Great teamwork/));
    fireEvent.click(screen.getByLabelText("Cat"));
    fireEvent.change(screen.getByLabelText(/Note/), { target: { value: " Shipped on time " } });
    expect(screen.getByText("483 characters left")).toBeTruthy();
    fireEvent.click(send);
    await waitFor(() => expect(onSend).toHaveBeenCalledWith({ badge: "teamwork", recipientIds: ["c"], note: "Shipped on time" }, expect.any(String)));
  });

  it("chooses the only other person in a one-on-one chat, keeps the same id when sending again after a failure, and lists all praise", async () => {
    const onSend = vi.fn((_praise: unknown, _id: string) => Promise.reject(new Error("offline")));
    show(onSend, [{ userId: "b", displayName: "Ben" }]);
    expect((screen.getByLabelText("Ben") as HTMLInputElement).checked).toBe(true);
    fireEvent.click(screen.getByLabelText(/Thank you/));
    fireEvent.click(screen.getByRole("button", { name: "Send praise" }));
    await waitFor(() => expect(onSend).toHaveBeenCalledTimes(1));
    expect(await screen.findByRole("alert")).toBeTruthy();
    fireEvent.click(screen.getByText("Send praise").closest("button")!);
    await waitFor(() => expect(onSend).toHaveBeenCalledTimes(2));
    expect(onSend.mock.calls[1]![1]).toBe(onSend.mock.calls[0]![1]);
    fireEvent.click(screen.getByRole("button", { name: "All praise (last six months)" }));
    expect(await screen.findByText("Nice fix")).toBeTruthy();
    expect(screen.getByText(/Ann to Me/)).toBeTruthy();
  });
});
