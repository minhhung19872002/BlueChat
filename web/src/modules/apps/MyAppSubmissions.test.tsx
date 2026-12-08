import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const apps = { mySubmissions: vi.fn(), submit: vi.fn() };
vi.mock("../../api/apps", async (original) => ({ ...(await original<typeof import("../../api/apps")>()), appsApi: apps }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { MyAppSubmissions } = await import("./MyAppSubmissions");
const show = () => render(<QueryClientProvider client={new QueryClient()}><MyAppSubmissions /></QueryClientProvider>);
const rota = { id: "s1", appId: "a1", name: "Rota", description: "Shifts", blueIdClientId: "rota", contentUrl: "https://rota.example.com/tab",
  validDomains: ["*.rota.example.com"], status: "Published", submittedBy: "u1", submitterName: "Ann", submittedAt: "2026-12-08T09:00:00Z",
  decidedAt: "2026-12-08T10:00:00Z", reason: null };

describe("custom apps sent for approval (T-214)", () => {
  it("sends a new app with its client id, page and domains", async () => {
    apps.mySubmissions.mockResolvedValue([]);
    apps.submit.mockResolvedValue({ ...rota, appId: null, status: "Pending" });
    show();
    expect(await screen.findByText("You haven't sent any apps.")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Send an app for approval" }));
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: " Rota " } });
    fireEvent.change(screen.getByLabelText("BlueID client ID"), { target: { value: "rota" } });
    fireEvent.change(screen.getByLabelText("Tab page (https)"), { target: { value: "https://rota.example.com/tab" } });
    fireEvent.change(screen.getByLabelText("Valid domains (one per line)"), { target: { value: "*.Rota.example.com" } });
    fireEvent.click(screen.getByRole("button", { name: "Send for approval" }));
    await waitFor(() => expect(apps.submit).toHaveBeenCalledWith({ appId: null, name: "Rota", description: null, blueIdClientId: "rota",
      contentUrl: "https://rota.example.com/tab", validDomains: ["*.rota.example.com"] }));
  });

  it("shows what became of each and sends an update of a published app; a rejection shows its reason", async () => {
    apps.mySubmissions.mockResolvedValue([{ ...rota, id: "s2", status: "Rejected", reason: "Use v3", contentUrl: "https://rota.example.com/v2" }, rota]);
    apps.submit.mockResolvedValue({ ...rota, status: "Pending" });
    show();
    expect(await screen.findByText("Reason: Use v3")).toBeTruthy();
    expect(screen.getByText("Rejected")).toBeTruthy();
    expect(screen.getByText("Published")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Send an update" }));
    fireEvent.change(screen.getByLabelText("Tab page (https)"), { target: { value: "https://rota.example.com/v3" } });
    fireEvent.click(screen.getByRole("button", { name: "Send for approval" }));
    await waitFor(() => expect(apps.submit).toHaveBeenCalledWith(expect.objectContaining({ appId: "a1", contentUrl: "https://rota.example.com/v3",
      validDomains: ["*.rota.example.com"] })));
  });
});
