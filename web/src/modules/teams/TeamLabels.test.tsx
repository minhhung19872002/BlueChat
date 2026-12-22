import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { TeamLabel } from "../../api/teamLabels";
import "../../i18n";

const api = { list: vi.fn(), create: vi.fn(), remove: vi.fn() };
vi.mock("../../api/teamLabels", async (original) => ({ ...(await original<typeof import("../../api/teamLabels")>()), teamLabelsApi: api }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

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
    fireEvent.click(within(row).getByRole("button"));
    await waitFor(() => expect(api.remove).toHaveBeenCalledWith("l1"));
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: " Board " } });
    fireEvent.change(screen.getByLabelText("Who can join"), { target: { value: "1" } });
    fireEvent.change(screen.getByLabelText("Teams invited to shared channels"), { target: { value: "3" } });
    fireEvent.click(screen.getByLabelText("Owners can add guests"));
    fireEvent.click(screen.getByRole("button", { name: "Add label" }));
    await waitFor(() => expect(api.create).toHaveBeenCalledWith({ name: "Board", description: null, privacy: 1, allowGuests: false, discoverable: true, sharing: 3 }));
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
