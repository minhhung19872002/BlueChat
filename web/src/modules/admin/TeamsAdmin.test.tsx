import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const teams = { create: vi.fn(), list: vi.fn(), members: vi.fn(), setArchived: vi.fn(), remove: vi.fn(), restore: vi.fn(), setMember: vi.fn(), removeMember: vi.fn(),
  channels: vi.fn(), updateChannel: vi.fn(), removeChannel: vi.fn(), restoreChannel: vi.fn(), channelMembers: vi.fn(), setChannelMember: vi.fn(),
  removeChannelMember: vi.fn(), expiration: vi.fn(), setExpiration: vi.fn(), tagging: vi.fn(), setTagging: vi.fn(), get: vi.fn(), update: vi.fn(), renew: vi.fn() };
const people = vi.fn();
vi.mock("../../api/adminTeams", async (original) => ({ ...(await original<typeof import("../../api/adminTeams")>()), adminTeamsApi: teams }));
vi.mock("../../api/client", async (original) => ({ ...(await original<typeof import("../../api/client")>()), api: { people: (q: string) => people(q) } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { TeamsAdmin, TaggingSetting, TeamExpirationSetting } = await import("./TeamsAdmin");
const team = { id: "t1", name: "Lonely", visibility: 0, members: 1, owners: 0, channels: 1, archived: false, createdAt: "", deletedAt: null };

describe("teams admin", () => {
  it("turns team expiration on with 180, 365 or a custom number of days, and off (T-741)", async () => {
    teams.expiration.mockResolvedValue({ lifetimeDays: null });
    teams.setExpiration.mockImplementation((lifetimeDays: number | null) => Promise.resolve({ lifetimeDays }));
    render(<QueryClientProvider client={new QueryClient()}><TeamExpirationSetting canEdit /></QueryClientProvider>);
    const lifetime = await screen.findByLabelText("Team lifetime");
    fireEvent.change(lifetime, { target: { value: "365" } });
    await waitFor(() => expect(teams.setExpiration).toHaveBeenCalledWith(365));
    fireEvent.change(screen.getByLabelText("Team lifetime"), { target: { value: "custom" } });
    const custom = screen.getByRole("spinbutton");
    fireEvent.change(custom, { target: { value: "20" } });
    expect((screen.getByRole("button", { name: "Save" }) as HTMLButtonElement).disabled).toBe(true);
    fireEvent.change(custom, { target: { value: "45" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(teams.setExpiration).toHaveBeenCalledWith(45));
    fireEvent.change(screen.getByLabelText("Team lifetime"), { target: { value: "off" } });
    await waitFor(() => expect(teams.setExpiration).toHaveBeenCalledWith(null));
  });

  it("chooses who manages tags, and whether owners may change it (T-895)", async () => {
    teams.tagging.mockResolvedValue({ managers: 0, ownersCanChange: true });
    teams.setTagging.mockImplementation((value: unknown) => Promise.resolve(value));
    render(<QueryClientProvider client={new QueryClient()}><TaggingSetting canEdit /></QueryClientProvider>);
    fireEvent.click(await screen.findByLabelText("Team owners can change who can manage tags"));
    await waitFor(() => expect(teams.setTagging).toHaveBeenCalledWith({ managers: 0, ownersCanChange: false }));
    fireEvent.change(screen.getByLabelText("Who can manage tags"), { target: { value: "3" } });
    await waitFor(() => expect(teams.setTagging).toHaveBeenCalledWith({ managers: 3, ownersCanChange: false }));
    await waitFor(() => expect(screen.queryByRole("checkbox")).toBeNull());
  });

  it("adds a team for the owners chosen (T-907)", async () => {
    teams.list.mockResolvedValue([]);
    teams.create.mockResolvedValue({});
    people.mockResolvedValue([{ userId: "b", displayName: "Bob" }]);
    render(<QueryClientProvider client={new QueryClient()}><TeamsAdmin canEdit /></QueryClientProvider>);
    fireEvent.click(screen.getByRole("button", { name: "Add a team" }));
    const form = within(screen.getByRole("form", { name: "Add a team" }));
    fireEvent.change(form.getAllByRole("textbox")[0]!, { target: { value: " Warehouse " } });
    const create = form.getByRole("button", { name: "Create the team" }) as HTMLButtonElement;
    expect(create.disabled).toBe(true);
    fireEvent.change(form.getByLabelText("Owners"), { target: { value: "bo" } });
    fireEvent.click(await form.findByRole("button", { name: "Bob" }));
    fireEvent.click(create);
    await waitFor(() => expect(teams.create).toHaveBeenCalledWith({ name: "Warehouse", description: null, visibility: 1, firstChannelName: "General", ownerIds: ["b"] }));
    await waitFor(() => expect(screen.queryByRole("form", { name: "Add a team" })).toBeNull());
  });

  it("shows the columns chosen, and keeps the choice (T-931)", async () => {
    localStorage.removeItem("bc.admin.teamColumns");
    teams.list.mockResolvedValue([{ ...team, channels: 4, privateChannels: 1, sharedChannels: 1, description: "Spare parts" }]);
    const { unmount } = render(<QueryClientProvider client={new QueryClient()}><TeamsAdmin canEdit={false} /></QueryClientProvider>);
    expect(await screen.findByRole("columnheader", { name: "Guests" })).toBeTruthy();
    expect(screen.queryByText("Spare parts")).toBeNull();
    fireEvent.click(screen.getByLabelText("Description"));
    fireEvent.click(screen.getByLabelText("Guests"));
    expect(screen.getByRole("cell", { name: "Spare parts" })).toBeTruthy();
    expect(screen.queryByRole("columnheader", { name: "Guests" })).toBeNull();
    unmount();
    render(<QueryClientProvider client={new QueryClient()}><TeamsAdmin canEdit={false} /></QueryClientProvider>);
    expect(await screen.findByRole("cell", { name: "Spare parts" })).toBeTruthy();
    localStorage.removeItem("bc.admin.teamColumns");
  });

  it("finds teams about to expire, renews them, and edits a team's details and permissions (T-898)", async () => {
    teams.list.mockResolvedValue([{ ...team, owners: 1, guests: 2, privateChannels: 1, sharedChannels: 0, expiresAt: "2027-01-05T00:00:00Z" }]);
    teams.renew.mockResolvedValue({});
    teams.update.mockResolvedValue({});
    const settings = { membersCanCreateUpdateChannels: true, membersCanDeleteRestoreChannels: true, membersCanCreatePrivateChannels: true, membersCanManageTags: true };
    teams.get.mockResolvedValue({ id: "t1", name: "Lonely", description: null, visibility: 1, settings, tagsLocked: true });
    render(<QueryClientProvider client={new QueryClient()}><TeamsAdmin canEdit /></QueryClientProvider>);
    fireEvent.change(screen.getByLabelText("Show"), { target: { value: "14" } });
    await waitFor(() => expect(teams.list).toHaveBeenLastCalledWith("", false, false, 14));
    expect(await screen.findByRole("cell", { name: "2" })).toBeTruthy();
    expect(screen.getByRole("cell", { name: "Jan 5, 2027" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Renew now" }));
    await waitFor(() => expect(teams.renew).toHaveBeenCalledWith("t1"));
    fireEvent.click(screen.getByRole("button", { name: "Edit" }));
    fireEvent.change(await screen.findByLabelText("Team name"), { target: { value: " Friends " } });
    fireEvent.change(screen.getByLabelText("Who can join"), { target: { value: "0" } });
    fireEvent.click(screen.getByLabelText("Create private channels"));
    expect((screen.getByLabelText("Manage tags") as HTMLInputElement).disabled).toBe(true);
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(teams.update).toHaveBeenCalledWith("t1", { name: "Friends", description: null, visibility: 0,
      settings: { ...settings, membersCanCreatePrivateChannels: false } }));
  });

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

  it("lists a team's channels with private ones and renames, deletes and restores them", async () => {
    teams.list.mockResolvedValue([{ ...team, owners: 1 }]);
    teams.channels.mockResolvedValue([
      { id: "g", name: "General", description: null, type: 0, isGeneral: true, members: 3, owners: 1, deletedAt: null },
      { id: "s", name: "Secret", description: null, type: 1, isGeneral: false, members: 2, owners: 1, deletedAt: null },
      { id: "o", name: "Old", description: null, type: 0, isGeneral: false, members: 3, owners: 1, deletedAt: "2026-12-05T00:00:00Z" },
    ]);
    teams.updateChannel.mockResolvedValue({});
    teams.removeChannel.mockResolvedValue(true);
    teams.restoreChannel.mockResolvedValue({});
    vi.spyOn(window, "prompt").mockReturnValue("Plans");
    vi.spyOn(window, "confirm").mockReturnValue(true);
    render(<QueryClientProvider client={new QueryClient()}><TeamsAdmin canEdit /></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("button", { name: "Channels" }));
    const group = await screen.findByRole("group", { name: "Channels of Lonely" });
    expect(await screen.findByText("Private")).toBeTruthy();
    expect(screen.getByText("2 people, 1 owners")).toBeTruthy();
    expect(screen.getAllByRole("button", { name: "Rename" })).toHaveLength(1);
    fireEvent.click(screen.getByRole("button", { name: "Rename" }));
    await waitFor(() => expect(teams.updateChannel).toHaveBeenCalledWith("t1", "s", "Plans", null));
    const deletes = group.querySelectorAll("button");
    fireEvent.click([...deletes].find((b) => b.textContent === "Delete")!);
    await waitFor(() => expect(teams.removeChannel).toHaveBeenCalledWith("t1", "s"));
    fireEvent.click(screen.getAllByRole("button", { name: "Restore" })[0]!);
    await waitFor(() => expect(teams.restoreChannel).toHaveBeenCalledWith("t1", "o"));
  });

  it("manages a private channel's people from outside it: adds someone of the team, changes a role, removes someone (T-230)", async () => {
    teams.list.mockResolvedValue([{ ...team, owners: 1, members: 3 }]);
    teams.channels.mockResolvedValue([
      { id: "g", name: "General", description: null, type: 0, isGeneral: true, members: 3, owners: 1, deletedAt: null },
      { id: "s", name: "Secret", description: null, type: 1, isGeneral: false, members: 2, owners: 1, deletedAt: null },
    ]);
    teams.channelMembers.mockResolvedValue([{ userId: "a", displayName: "Ann", email: null, role: 0 }, { userId: "b", displayName: "Bob", email: null, role: 1 }]);
    teams.members.mockResolvedValue([{ userId: "a", displayName: "Ann", email: null, role: 0 }, { userId: "b", displayName: "Bob", email: null, role: 1 },
      { userId: "c", displayName: "Cy", email: null, role: 1 }]);
    teams.setChannelMember.mockResolvedValue([]);
    teams.removeChannelMember.mockResolvedValue(true);
    render(<QueryClientProvider client={new QueryClient()}><TeamsAdmin canEdit /></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("button", { name: "Channels" }));
    await screen.findByText("Secret");
    // Only private and shared channels have people of their own.
    expect(screen.getAllByRole("button", { name: "People" })).toHaveLength(1);
    fireEvent.click(screen.getByRole("button", { name: "People" }));
    const people = await screen.findByRole("group", { name: "People of Secret" });
    fireEvent.change(await screen.findByLabelText("Role of Bob"), { target: { value: "0" } });
    await waitFor(() => expect(teams.setChannelMember).toHaveBeenCalledWith("t1", "s", "b", 0));
    // Someone to add comes from the team (a private channel takes its team's people), not already in the channel.
    fireEvent.change(people.querySelector("input")!, { target: { value: "y" } });
    expect(await screen.findByText("Cy")).toBeTruthy();
    expect(screen.queryAllByRole("button", { name: "as owner" })).toHaveLength(1);
    fireEvent.click(screen.getByRole("button", { name: "as member" }));
    await waitFor(() => expect(teams.setChannelMember).toHaveBeenCalledWith("t1", "s", "c", 1));
    fireEvent.click(screen.getAllByRole("button", { name: "Remove" })[0]!);
    await waitFor(() => expect(teams.removeChannelMember).toHaveBeenCalledWith("t1", "s", "a"));
  });

  it("restores several deleted teams at once and names the ones that could not come back (T-917)", async () => {
    const gone = { ...team, owners: 1, deletedAt: "2026-12-05T00:00:00Z" };
    teams.list.mockResolvedValue([{ ...gone, name: "One" }, { ...gone, id: "t2", name: "Two" }, { ...gone, id: "t3", name: "Three" }]);
    teams.restore.mockImplementation((id: string) => id === "t2" ? Promise.reject(new Error("no")) : Promise.resolve(true));
    render(<QueryClientProvider client={new QueryClient()}><TeamsAdmin canEdit /></QueryClientProvider>);
    const button = await screen.findByRole<HTMLButtonElement>("button", { name: "Restore chosen teams (0)" });
    expect(button.disabled).toBe(true);
    fireEvent.click(screen.getByLabelText("Choose all"));
    fireEvent.click(screen.getByLabelText("Choose Three"));
    fireEvent.click(screen.getByRole("button", { name: "Restore chosen teams (2)" }));
    expect((await screen.findByRole("alert")).textContent).toBe("Could not restore: Two");
    expect(teams.restore.mock.calls.map(([id]) => id as string)).toEqual(["t1", "t2"]);
    expect(screen.getByLabelText<HTMLInputElement>("Choose Two").checked).toBe(true);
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
