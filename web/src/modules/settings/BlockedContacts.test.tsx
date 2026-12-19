import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { Form } from "antd";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

Object.defineProperty(window, "matchMedia", { writable: true, value: () => ({ matches: false, addListener: () => undefined, removeListener: () => undefined, addEventListener: () => undefined, removeEventListener: () => undefined }) });

const { api } = vi.hoisted(() => ({ api: { blockedContacts: vi.fn(), answerExternal: vi.fn() } }));
vi.mock("../../api/client", () => ({ api }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { BlockedContacts } = await import("./BlockedContacts");

describe("blocked contacts (T-742)", () => {
  it("lists the people I blocked and unblocks one", async () => {
    api.blockedContacts.mockResolvedValueOnce([{ conversationId: "c1", displayName: "Eve North", email: "eve@north.test", group: false }]).mockResolvedValue([]);
    api.answerExternal.mockResolvedValue({});
    render(<QueryClientProvider client={new QueryClient()}><Form><BlockedContacts /></Form></QueryClientProvider>);
    expect(api.blockedContacts).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Edit blocked contacts" }));
    expect(await screen.findByText("Eve North")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Unblock Eve North" }));
    await waitFor(() => expect(api.answerExternal).toHaveBeenCalledWith("c1", false));
    expect(await screen.findByText("You haven't blocked anyone.")).toBeTruthy();
  });
});
