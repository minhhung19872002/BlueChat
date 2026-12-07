import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const bots = { available: vi.fn(), teamBots: vi.fn(), install: vi.fn(), uninstall: vi.fn(), chatBots: vi.fn(), installInChat: vi.fn(), uninstallFromChat: vi.fn() };
vi.mock("../../api/bots", () => ({ botsApi: bots }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { TeamBotsSection } = await import("./TeamBotsSection");
const show = (props: { teamId?: string; chatId?: string; canManage: boolean }) =>
  render(<QueryClientProvider client={new QueryClient()}><TeamBotsSection {...props} /></QueryClientProvider>);

describe("bots of a team or a group chat", () => {
  it("adds and removes a bot in a group chat (T-212)", async () => {
    bots.chatBots.mockResolvedValue([{ id: "b1", name: "HelpBot", description: null }]);
    bots.available.mockResolvedValue([{ id: "b1", name: "HelpBot", description: null }, { id: "b2", name: "PollBot", description: null }]);
    bots.installInChat.mockResolvedValue([]);
    bots.uninstallFromChat.mockResolvedValue(true);
    show({ chatId: "g1", canManage: true });
    expect(await screen.findByText("@HelpBot")).toBeTruthy();
    fireEvent.change(await screen.findByLabelText("Add bot"), { target: { value: "b2" } });
    fireEvent.click(screen.getByRole("button", { name: "Add bot" }));
    await waitFor(() => expect(bots.installInChat).toHaveBeenCalledWith("g1", "b2"));
    fireEvent.click(screen.getByRole("button", { name: "Remove" }));
    await waitFor(() => expect(bots.uninstallFromChat).toHaveBeenCalledWith("g1", "b1"));
    expect(bots.teamBots).not.toHaveBeenCalled();
  });

  it("says a group chat has no bot yet", async () => {
    bots.chatBots.mockResolvedValue([]);
    bots.available.mockResolvedValue([]);
    show({ chatId: "g1", canManage: true });
    expect(await screen.findByText("No bots in this chat. Add one and @mention it.")).toBeTruthy();
  });
});
