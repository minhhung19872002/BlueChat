import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import i18n from "../../i18n";

const roles = vi.hoisted(() => ({ list: vi.fn(), create: vi.fn(), update: vi.fn(), remove: vi.fn(), assign: vi.fn(), unassign: vi.fn() }));
vi.mock("../../api/customRoles", () => ({ customRolesApi: roles }));
vi.mock("../../api/client", async (original) => ({ ...(await original<object>()), api: { people: vi.fn().mockResolvedValue([]) } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });
const { CustomRolesAdmin } = await import("./CustomRolesAdmin");

const helper = { id: "r1", name: "Policy helper", description: null, permissions: ["chat.admin.policies.view"],
  members: [{ userId: "u1", displayName: "Lan", email: null }] };

describe("custom admin roles (T-527)", () => {
  it("makes a role from the permissions one holds, and takes it from someone", async () => {
    await i18n.changeLanguage("en");
    roles.list.mockResolvedValue({ roles: [helper], grantable: ["chat.admin.policies.view", "chat.admin.policies.edit"] });
    roles.create.mockResolvedValue({ ...helper, id: "r2" });
    roles.unassign.mockResolvedValue({ ...helper, members: [] });
    render(<QueryClientProvider client={new QueryClient()}><CustomRolesAdmin canEdit /></QueryClientProvider>);
    const card = await screen.findByRole("listitem", { name: "Policy helper" });
    expect(within(card).getByText("See policies")).toBeTruthy();
    fireEvent.click(within(card).getByRole("button", { name: "Take the role from Lan" }));
    await waitFor(() => expect(roles.unassign).toHaveBeenCalledWith("r1", "u1"));

    fireEvent.click(screen.getByRole("button", { name: "New role" }));
    const form = screen.getByRole("form", { name: "New role" });
    expect(within(form).getAllByRole("checkbox").map((box) => box.parentElement!.textContent)).toEqual(["See policies", "Change and assign policies"]);
    fireEvent.change(within(form).getByLabelText("Name"), { target: { value: "Policies" } });
    fireEvent.click(within(form).getByRole("checkbox", { name: "Change and assign policies" }));
    fireEvent.click(within(form).getByRole("button", { name: "Save role" }));
    await waitFor(() => expect(roles.create).toHaveBeenCalledWith("Policies", "", ["chat.admin.policies.edit"]));
  });

  it("shows roles without changing them to someone who may only look", async () => {
    roles.list.mockResolvedValue({ roles: [helper], grantable: [] });
    render(<QueryClientProvider client={new QueryClient()}><CustomRolesAdmin canEdit={false} /></QueryClientProvider>);
    await screen.findByRole("listitem", { name: "Policy helper" });
    expect(screen.queryByRole("button", { name: "New role" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Edit" })).toBeNull();
  });
});
