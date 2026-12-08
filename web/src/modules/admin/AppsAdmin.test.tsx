import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const apps = { list: vi.fn(), create: vi.fn(), update: vi.fn(), remove: vi.fn(), pending: vi.fn(() => Promise.resolve([] as unknown[])),
  publish: vi.fn(), reject: vi.fn() };
vi.mock("../../api/apps", async (original) => ({ ...(await original<typeof import("../../api/apps")>()), appsApi: apps }));
afterEach(() => { cleanup(); vi.clearAllMocks(); apps.pending.mockImplementation(() => Promise.resolve([])); });

const { AppsAdmin } = await import("./AppsAdmin");
const show = (canEdit = true) => render(<QueryClientProvider client={new QueryClient()}><AppsAdmin canEdit={canEdit} /></QueryClientProvider>);
const tasks = { id: "a1", name: "Tasks", description: null, blueIdClientId: "tasks", contentUrl: "https://tasks.example.com/tab", validDomains: ["*.cdn.example.com"],
  enabled: true, tabs: 2 };

describe("apps admin (D87)", () => {
  it("publishes or rejects (with a reason) the custom apps people sent; an update says which app it changes (T-214)", async () => {
    apps.list.mockResolvedValue([tasks]);
    const sent = { id: "s1", appId: null, name: "Rota", description: "Shifts", blueIdClientId: "rota", contentUrl: "https://rota.example.com/tab",
      validDomains: [], status: "Pending", submittedBy: "u2", submitterName: "Ann", submittedAt: "2026-12-08T09:00:00Z", decidedAt: null, reason: null };
    apps.pending.mockResolvedValue([sent, { ...sent, id: "s2", appId: "a1", name: "Tasks", contentUrl: "https://tasks.example.com/v2" }]);
    apps.publish.mockResolvedValue({ ...sent, status: "Published" });
    apps.reject.mockResolvedValue({ ...sent, status: "Rejected" });
    show();
    await screen.findByText("Update of Tasks");
    const waiting = screen.getByRole("region", { name: "Pending approval" });
    expect(waiting.textContent).toContain("New app");
    expect(waiting.textContent).toContain("Update of Tasks");
    expect(waiting.textContent).toContain("sent by Ann");
    fireEvent.click(screen.getAllByRole("button", { name: "Publish" })[0]!);
    await waitFor(() => expect(apps.publish).toHaveBeenCalledWith("s1"));
    fireEvent.click(screen.getAllByRole("button", { name: "Reject" })[1]!);
    fireEvent.change(screen.getByLabelText("Reason (the sender sees it)"), { target: { value: " Use v3 " } });
    fireEvent.click(within(screen.getByRole("form", { name: "Reject" })).getByRole("button", { name: "Reject" }));
    await waitFor(() => expect(apps.reject).toHaveBeenCalledWith("s2", "Use v3"));
  });

  it("viewers see what waits but cannot decide", async () => {
    apps.list.mockResolvedValue([]);
    apps.pending.mockResolvedValueOnce([{ id: "s1", appId: null, name: "Rota", description: null, blueIdClientId: "rota", contentUrl: "https://rota.example.com/tab",
      validDomains: [], status: "Pending", submittedBy: "u2", submitterName: "Ann", submittedAt: "2026-12-08T09:00:00Z", decidedAt: null, reason: null }]);
    show(false);
    expect(await screen.findByText("Rota")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Publish" })).toBeNull();
  });

  it("adds an app with its client id, page and valid domains", async () => {
    apps.list.mockResolvedValue([]);
    apps.create.mockResolvedValue(tasks);
    show();
    fireEvent.click(await screen.findByRole("button", { name: "Add an app" }));
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Tasks" } });
    fireEvent.change(screen.getByLabelText("BlueID client ID"), { target: { value: "tasks" } });
    fireEvent.change(screen.getByLabelText("Tab page (https)"), { target: { value: "https://tasks.example.com/tab" } });
    fireEvent.change(screen.getByLabelText("Valid domains (one per line)"), { target: { value: "*.CDN.example.com\n login.example.net " } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(apps.create).toHaveBeenCalledWith({ name: "Tasks", description: null, blueIdClientId: "tasks",
      contentUrl: "https://tasks.example.com/tab", validDomains: ["*.cdn.example.com", "login.example.net"], enabled: true }));
  });

  it("turns an app off; viewers only look", async () => {
    apps.list.mockResolvedValue([tasks]);
    apps.update.mockResolvedValue({ ...tasks, enabled: false });
    show();
    fireEvent.click(await screen.findByRole("button", { name: "Turn off" }));
    await waitFor(() => expect(apps.update).toHaveBeenCalledWith("a1", expect.objectContaining({ enabled: false, validDomains: ["*.cdn.example.com"] })));
    cleanup();
    show(false);
    expect(await screen.findByText("Tasks")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Turn off" })).toBeNull();
  });
});
