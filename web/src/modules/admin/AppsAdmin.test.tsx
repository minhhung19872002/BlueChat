import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const apps = { list: vi.fn(), create: vi.fn(), update: vi.fn(), remove: vi.fn() };
vi.mock("../../api/apps", async (original) => ({ ...(await original<typeof import("../../api/apps")>()), appsApi: apps }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { AppsAdmin } = await import("./AppsAdmin");
const show = (canEdit = true) => render(<QueryClientProvider client={new QueryClient()}><AppsAdmin canEdit={canEdit} /></QueryClientProvider>);
const tasks = { id: "a1", name: "Tasks", description: null, blueIdClientId: "tasks", contentUrl: "https://tasks.example.com/tab", validDomains: ["*.cdn.example.com"],
  enabled: true, tabs: 2 };

describe("apps admin (D87)", () => {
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
