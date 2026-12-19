import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
const { api } = vi.hoisted(() => ({ api: { get: vi.fn(), create: vi.fn(), setSenders: vi.fn(), remove: vi.fn() } }));
vi.mock("../../api/channelEmail", () => ({ channelEmailApi: api }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { ChannelEmailPanel } = await import("./ChannelEmailPanel");
const show = () => render(<QueryClientProvider client={new QueryClient()}><ChannelEmailPanel teamId="t1" channelId="c1" channelName="Sales" onClose={vi.fn()} /></QueryClientProvider>);
const address = { address: "abc@channels.test", senders: "Anyone", domains: [], available: true, youMayManage: true };

describe("channel email address (T-754)", () => {
  it("gets the address, then limits senders to some domains and removes it after the warning", async () => {
    api.get.mockResolvedValue({ address: null, senders: "Anyone", domains: [], available: true, youMayManage: false });
    api.create.mockResolvedValue(address);
    api.setSenders.mockResolvedValue({ ...address, senders: "Domains", domains: ["example.com", "partner.vn"] });
    api.remove.mockResolvedValue({ address: null, senders: "Anyone", domains: [], available: true, youMayManage: false });
    show();
    fireEvent.click(await screen.findByRole("button", { name: "channelEmail.get" }));
    expect(((await screen.findByLabelText("channelEmail.address")) as HTMLInputElement).value).toBe("abc@channels.test");
    fireEvent.click(screen.getByLabelText("channelEmail.sendersDomains"));
    fireEvent.change(screen.getByLabelText("channelEmail.domains"), { target: { value: "example.com, partner.vn" } });
    fireEvent.click(screen.getByRole("button", { name: "channelEmail.save" }));
    await waitFor(() => expect(api.setSenders).toHaveBeenCalledWith("t1", "c1", "Domains", ["example.com", "partner.vn"]));
    fireEvent.click(screen.getByRole("button", { name: "channelEmail.remove" }));
    expect(screen.getByRole("alert").textContent).toContain("channelEmail.removeConfirm");
    fireEvent.click(screen.getAllByRole("button", { name: "channelEmail.remove" })[0]!);
    await waitFor(() => expect(api.remove).toHaveBeenCalledWith("t1", "c1"));
    expect(await screen.findByRole("button", { name: "channelEmail.get" })).toBeTruthy();
  });

  it("says so when the organisation does not allow it, and hides the settings from others", async () => {
    api.get.mockResolvedValueOnce({ address: null, senders: "Anyone", domains: [], available: false, youMayManage: false });
    show();
    expect(await screen.findByText("channelEmail.unavailable")).toBeTruthy();
    cleanup();
    api.get.mockResolvedValueOnce({ ...address, youMayManage: false });
    show();
    expect(await screen.findByLabelText("channelEmail.address")).toBeTruthy();
    expect(screen.queryByText("channelEmail.whoMaySend")).toBeNull();
    expect(screen.queryByRole("button", { name: "channelEmail.remove" })).toBeNull();
  });
});
