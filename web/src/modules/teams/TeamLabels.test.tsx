import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { TeamLabel } from "../../api/teamLabels";
import "../../i18n";
import { useSession } from "../../store/session";

const api = { list: vi.fn(), create: vi.fn(), update: vi.fn(), remove: vi.fn() };
vi.mock("../../api/teamLabels", async (original) => ({ ...(await original<typeof import("../../api/teamLabels")>()), teamLabelsApi: api }));
afterEach(() => { cleanup(); vi.clearAllMocks(); useSession.setState({ me: null }); });

const { TeamLabelsAdmin } = await import("../admin/TeamLabelsAdmin");
const { CreateTeamPanel, TeamManagePanel } = await import("./TeamPanels");
const secret: TeamLabel = { id: "l1", name: "Secret", description: "Plans", privacy: 1, allowGuests: false, discoverable: false, sharing: 2 };
const plain: TeamLabel = { id: "l2", name: "Plain", description: null, privacy: null, allowGuests: true, discoverable: true, sharing: 0 };

describe("sensitivity labels for teams (T-918)", () => {
  it("lets an admin add and delete a label and says what each enforces", async () => {
    api.list.mockResolvedValue([secret, plain]);
    api.create.mockResolvedValue(secret);
    api.remove.mockResolvedValue({});
    vi.spyOn(window, "confirm").mockReturnValue(true);
    render(<QueryClientProvider client={new QueryClient()}><TeamLabelsAdmin canEdit /></QueryClientProvider>);
    const row = await screen.findByRole("listitem", { name: "Secret" });
    expect(row.textContent).toContain("Who can join: Private · No guests · Not found when discovering private teams · Shared channels: teams with the same label only");
    expect(screen.getByRole("listitem", { name: "Plain" }).textContent).toContain("Sets nothing");
    fireEvent.click(within(row).getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(api.remove).toHaveBeenCalledWith("l1"));
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: " Board " } });
    fireEvent.change(screen.getByLabelText("Who can join"), { target: { value: "1" } });
    fireEvent.change(screen.getByLabelText("Teams invited to shared channels"), { target: { value: "3" } });
    fireEvent.click(screen.getByLabelText("Owners can add guests"));
    fireEvent.click(screen.getByRole("button", { name: "Add label" }));
    await waitFor(() => expect(api.create).toHaveBeenCalledWith({ name: "Board", description: null, privacy: 1, allowGuests: false, discoverable: true, sharing: 3, default: false, allowForwarding: true }));
  });

  it("changes a label and makes it the default for new teams (T-923)", async () => {
    api.list.mockResolvedValue([{ ...secret, default: true }, plain]);
    api.update.mockResolvedValue(plain);
    render(<QueryClientProvider client={new QueryClient()}><TeamLabelsAdmin canEdit /></QueryClientProvider>);
    expect((await screen.findByRole("listitem", { name: "Secret" })).textContent).toContain("Default for new teams");
    fireEvent.click(within(screen.getByRole("listitem", { name: "Plain" })).getByRole("button", { name: "Edit" }));
    const form = screen.getByRole("form", { name: "Change label" });
    fireEvent.change(within(form).getByLabelText("Name"), { target: { value: "Open" } });
    fireEvent.click(within(form).getByLabelText("Apply to new teams by default"));
    fireEvent.click(within(form).getByRole("button", { name: "Save" }));
    await waitFor(() => expect(api.update).toHaveBeenCalledWith("l2", { name: "Open", description: null, privacy: null, allowGuests: true, discoverable: true, sharing: 0, default: true }));
    expect(await screen.findByRole("form", { name: "Add label" })).toBeTruthy();
  });

  it("starts a new team with the default label, and says so when the creator takes it off (T-923)", async () => {
    const onCreate = vi.fn().mockResolvedValue(undefined);
    render(<CreateTeamPanel search={vi.fn().mockResolvedValue([])} onCreate={onCreate} onClose={vi.fn()} labels={[secret, { ...plain, default: true }]} />);
    fireEvent.change(screen.getByRole("textbox", { name: "Team name" }), { target: { value: "Sales" } });
    fireEvent.click(screen.getByRole("button", { name: "Create team" }));
    await waitFor(() => expect(onCreate).toHaveBeenCalledWith(expect.objectContaining({ labelId: "l2" })));
    fireEvent.change(screen.getByLabelText("Sensitivity"), { target: { value: "" } });
    await waitFor(() => expect((screen.getByRole("button", { name: "Create team" }) as HTMLButtonElement).disabled).toBe(false));
    fireEvent.click(screen.getByRole("button", { name: "Create team" }));
    await waitFor(() => expect(onCreate).toHaveBeenLastCalledWith(expect.objectContaining({ labelId: "00000000-0000-0000-0000-000000000000" })));
  });

  it("waits for a label where the policy requires one, also for a copy of a team without one (T-923)", () => {
    useSession.setState({ me: { requireTeamLabel: true } as never });
    render(<CreateTeamPanel search={vi.fn().mockResolvedValue([])} onCreate={vi.fn()} onCopy={vi.fn()} onClose={vi.fn()} labels={[secret, plain]} ownedTeams={[{ id: "t1", name: "Old" }]} />);
    fireEvent.change(screen.getByRole("textbox", { name: "Team name" }), { target: { value: "Sales" } });
    const create = () => (screen.getByRole("button", { name: "Create team" }) as HTMLButtonElement).disabled;
    expect(create()).toBe(true);
    fireEvent.click(screen.getByRole("radio", { name: "A team you own" }));
    expect(create()).toBe(true);
    fireEvent.change(screen.getByLabelText("Sensitivity"), { target: { value: "l2" } });
    expect(create()).toBe(false);
  });

  it("keeps the label of a team with shared channels (T-923)", () => {
    const noop = vi.fn().mockResolvedValue(undefined);
    const team = { id: "t1", name: "Sales", description: null, visibility: 1, myRole: 0, settings: {} as never, channels: [{ id: "c", name: "Both", type: 2 }] as never, archived: false, label: secret };
    render(<TeamManagePanel team={team} members={[]} deleted={[]} currentUserId="me" search={vi.fn().mockResolvedValue([])} labels={[secret, plain]} onRename={noop}
      onSettings={noop} onAdd={noop} onRole={noop} onRemove={noop} onRestore={noop} onLeave={noop} onClose={vi.fn()} />);
    expect((screen.getByLabelText(/^Sensitivity/) as HTMLSelectElement).disabled).toBe(true);
    expect(screen.getByText("The team has shared channels, so its label can't be changed.")).toBeTruthy();
  });

  it("sets and locks who can join when a new team gets a label", async () => {
    const onCreate = vi.fn().mockResolvedValue(undefined);
    render(<CreateTeamPanel search={vi.fn().mockResolvedValue([])} onCreate={onCreate} onClose={vi.fn()} labels={[secret, plain]} />);
    fireEvent.click(screen.getByRole("radio", { name: /^Public/ }));
    fireEvent.change(screen.getByRole("textbox", { name: "Team name" }), { target: { value: "Sales" } });
    fireEvent.change(screen.getByLabelText("Sensitivity"), { target: { value: "l1" } });
    expect((screen.getByRole("radio", { name: /^Private/ }) as HTMLInputElement).checked).toBe(true);
    expect(screen.getByText("Set by the sensitivity label.")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Create team" }));
    await waitFor(() => expect(onCreate).toHaveBeenCalledWith(expect.objectContaining({ visibility: 1, labelId: "l1" })));
  });

  it("changes a team's label only when the owner chose another one", async () => {
    const onRename = vi.fn().mockResolvedValue(undefined);
    const noop = vi.fn().mockResolvedValue(undefined);
    const team = { id: "t1", name: "Sales", description: null, visibility: 1, myRole: 0, settings: {} as never, channels: [], archived: false, label: secret };
    render(<TeamManagePanel team={team} members={[]} deleted={[]} currentUserId="me" search={vi.fn().mockResolvedValue([])} labels={[secret, plain]} onRename={onRename}
      onSettings={noop} onAdd={noop} onRole={noop} onRemove={noop} onRestore={noop} onLeave={noop} onClose={vi.fn()} />);
    const who = screen.getByLabelText(/^Who can join/) as HTMLSelectElement;
    expect(who.disabled).toBe(true);
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(onRename).toHaveBeenCalledWith("Sales", null, 1));
    fireEvent.change(screen.getByLabelText("Sensitivity"), { target: { value: "" } });
    expect(who.disabled).toBe(false);
    fireEvent.change(who, { target: { value: "0" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(onRename).toHaveBeenLastCalledWith("Sales", null, 0, "00000000-0000-0000-0000-000000000000"));
  });
});
