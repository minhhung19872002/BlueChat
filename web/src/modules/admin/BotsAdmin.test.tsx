import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const bots = { list: vi.fn(), create: vi.fn(), update: vi.fn(), renewKey: vi.fn(), remove: vi.fn() };
vi.mock("../../api/bots", async (original) => ({ ...(await original<typeof import("../../api/bots")>()), botsApi: bots }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { BotsAdmin } = await import("./BotsAdmin");
const show = (canEdit = true) => render(<QueryClientProvider client={new QueryClient()}><BotsAdmin canEdit={canEdit} /></QueryClientProvider>);
const help = { id: "b1", name: "HelpBot", description: null, blueIdClientId: "helpbot", endpoint: "https://bot.example.com/api", enabled: true, key: null };

describe("bots admin (D91)", () => {
  it("adds a bot and shows its key once", async () => {
    bots.list.mockResolvedValue([]);
    bots.create.mockResolvedValue({ ...help, key: "c2VjcmV0" });
    show();
    fireEvent.click(await screen.findByRole("button", { name: "Add a bot" }));
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: " HelpBot " } });
    fireEvent.change(screen.getByLabelText("BlueID client ID"), { target: { value: "helpbot" } });
    fireEvent.change(screen.getByLabelText("Messaging endpoint (https)"), { target: { value: "https://bot.example.com/api" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(bots.create).toHaveBeenCalledWith({ name: "HelpBot", description: null, blueIdClientId: "helpbot",
      endpoint: "https://bot.example.com/api", enabled: true }));
    expect(await screen.findByText("c2VjcmV0")).toBeTruthy();
  });

  it("renews a key; viewers only look", async () => {
    bots.list.mockResolvedValue([help]);
    bots.renewKey.mockResolvedValue({ ...help, key: "bmV3" });
    show();
    fireEvent.click(await screen.findByRole("button", { name: "New key" }));
    expect(await screen.findByText("bmV3")).toBeTruthy();
    cleanup();
    show(false);
    expect(await screen.findByText("HelpBot")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "New key" })).toBeNull();
  });
});
