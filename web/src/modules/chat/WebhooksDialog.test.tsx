import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const api = { mine: vi.fn(), create: vi.fn(), setEnabled: vi.fn(), remove: vi.fn() };
vi.mock("../../api/webhooks", () => ({ webhooksApi: api }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { WebhooksDialog } = await import("./WebhooksDialog");

describe("webhooks dialog", () => {
  it("creates a webhook into the chat, shows its URL once, and turns one off", async () => {
    api.mine.mockResolvedValue([{ id: "w1", name: "Alerts", conversationId: "c1", teamId: null, channelId: null, enabled: true, createdAt: "", lastUsedAt: null }]);
    api.create.mockResolvedValue({ id: "w2", name: "CI", url: "https://chat.test/api/v1/hooks/w2/secret" });
    api.setEnabled.mockResolvedValue({});
    render(<QueryClientProvider client={new QueryClient()}><WebhooksDialog target={{ conversationId: "c1" }} onClose={() => undefined} /></QueryClientProvider>);
    expect(await screen.findByText("Alerts")).toBeTruthy();
    fireEvent.change(screen.getByLabelText("Webhook name"), { target: { value: " CI " } });
    fireEvent.click(screen.getByRole("button", { name: "Create webhook" }));
    expect(((await screen.findByRole("textbox", { name: "Webhook URL" })) as HTMLInputElement).value).toBe("https://chat.test/api/v1/hooks/w2/secret");
    expect(api.create).toHaveBeenCalledWith("CI", { conversationId: "c1" });
    fireEvent.click(screen.getByRole("button", { name: "Turn off" }));
    expect(api.setEnabled).toHaveBeenCalledWith("w1", false);
  });
});
