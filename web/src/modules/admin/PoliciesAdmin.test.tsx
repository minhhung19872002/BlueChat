import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const policies = { list: vi.fn(), create: vi.fn(), update: vi.fn(), makeDefault: vi.fn(), remove: vi.fn(), assign: vi.fn(), unassign: vi.fn(), effective: vi.fn() };
const people = vi.fn();
vi.mock("../../api/policies", async (original) => ({ ...(await original<typeof import("../../api/policies")>()), policiesApi: policies }));
vi.mock("../../api/client", async (original) => ({ ...(await original<typeof import("../../api/client")>()), api: { people: (q: string) => people(q) } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { PoliciesAdmin } = await import("./PoliciesAdmin");
const show = (canEdit = true) => render(<QueryClientProvider client={new QueryClient()}><PoliciesAdmin canEdit={canEdit} /></QueryClientProvider>);

describe("policies admin", () => {
  it("creates a policy that stores only the settings changed from the platform's values", async () => {
    policies.list.mockResolvedValue([{ id: "p1", type: 0, name: "Global", isDefault: true, settings: {}, assigned: 0 }]);
    policies.create.mockResolvedValue({});
    show();
    expect(await screen.findByText("Global")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Make default" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "New policy" }));
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Locked" } });
    fireEvent.change(screen.getByLabelText("Edit sent messages"), { target: { value: "false" } });
    fireEvent.change(screen.getByLabelText("Read receipts"), { target: { value: "OffForEveryone" } });
    fireEvent.change(screen.getByLabelText("Largest file in chats (MB)"), { target: { value: "50" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(policies.create).toHaveBeenCalledWith(0, "Locked",
      { allowEditSentMessages: false, readReceipts: "OffForEveryone", maxChatFileMegabytes: 50 }));
  });

  it("assigns people and shows someone's effective policies; viewers only look", async () => {
    policies.list.mockResolvedValue([{ id: "p2", type: 0, name: "Locked", isDefault: false, settings: {}, assigned: 0 }]);
    policies.assign.mockResolvedValue({});
    people.mockResolvedValue([{ userId: "u1", displayName: "Ann", email: "ann@acme.test", isGuest: false }]);
    policies.effective.mockResolvedValue([{ type: 0, policyId: "p2", policyName: "Locked", assigned: true, settings: {} },
      { type: 1, policyId: null, policyName: null, assigned: false, settings: {} }]);
    show();
    fireEvent.click(await screen.findByRole("button", { name: "Assign" }));
    fireEvent.change(screen.getAllByPlaceholderText("Type at least 2 letters")[0]!, { target: { value: "An" } });
    fireEvent.click(await screen.findByRole("button", { name: "Ann (ann@acme.test)" }));
    fireEvent.click(screen.getAllByRole("button", { name: "Assign" }).at(-1)!);
    await waitFor(() => expect(policies.assign).toHaveBeenCalledWith("p2", ["u1"]));

    fireEvent.change(screen.getAllByPlaceholderText("Type at least 2 letters").at(-1)!, { target: { value: "An" } });
    fireEvent.click(await screen.findByRole("button", { name: "Ann (ann@acme.test)" }));
    expect(await screen.findByRole("button", { name: "Back to default" })).toBeTruthy();
    expect(screen.getByText("Platform value")).toBeTruthy();

    cleanup();
    show(false);
    expect(await screen.findByText("Locked")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Edit" })).toBeNull();
  });
});
