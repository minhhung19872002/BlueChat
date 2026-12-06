import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const teams = { list: vi.fn(), members: vi.fn(), setArchived: vi.fn(), remove: vi.fn(), restore: vi.fn(), setMember: vi.fn(), removeMember: vi.fn() };
const people = vi.fn();
vi.mock("../../api/adminTeams", () => ({ adminTeamsApi: teams }));
vi.mock("../../api/client", async (original) => ({ ...(await original<typeof import("../../api/client")>()), api: { people: (q: string) => people(q) } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { TeamsAdmin } = await import("./TeamsAdmin");
const team = { id: "t1", name: "Lonely", visibility: 0, members: 1, owners: 0, channels: 1, archived: false, createdAt: "", deletedAt: null };

describe("teams admin", () => {
  it("flags an ownerless team and makes someone its owner", async () => {
    teams.list.mockResolvedValue([team]);
    teams.members.mockResolvedValue([{ userId: "b", displayName: "Bob", email: null, role: 1 }]);
    teams.setMember.mockResolvedValue([]);
    people.mockResolvedValue([{ userId: "c", displayName: "Cy", email: null, isGuest: false }]);
    render(<QueryClientProvider client={new QueryClient()}><TeamsAdmin canEdit /></QueryClientProvider>);
    expect(await screen.findByText("no owner")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Members" }));
    fireEvent.change(await screen.findByLabelText("Role of Bob"), { target: { value: "0" } });
    await waitFor(() => expect(teams.setMember).toHaveBeenCalledWith("t1", "b", 0));
    fireEvent.change(screen.getByLabelText("Add someone"), { target: { value: "Cy" } });
    fireEvent.click(await screen.findByRole("button", { name: "as member" }));
    await waitFor(() => expect(teams.setMember).toHaveBeenCalledWith("t1", "c", 1));
  });

  it("restores a deleted team; viewers only look", async () => {
    teams.list.mockResolvedValue([{ ...team, owners: 1, deletedAt: "2026-12-05T00:00:00Z" }]);
    teams.restore.mockResolvedValue(true);
    render(<QueryClientProvider client={new QueryClient()}><TeamsAdmin canEdit /></QueryClientProvider>);
    fireEvent.change(screen.getByLabelText("Show"), { target: { value: "deleted" } });
    fireEvent.click(await screen.findByRole("button", { name: "Restore" }));
    await waitFor(() => expect(teams.restore).toHaveBeenCalledWith("t1"));
    cleanup();
    teams.list.mockResolvedValue([team]);
    render(<QueryClientProvider client={new QueryClient()}><TeamsAdmin canEdit={false} /></QueryClientProvider>);
    expect(await screen.findByText("Lonely")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Delete" })).toBeNull();
  });
});
