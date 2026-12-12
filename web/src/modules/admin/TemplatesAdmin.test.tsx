import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const teams = { list: vi.fn(), createTemplate: vi.fn(), updateTemplate: vi.fn(), deleteTemplate: vi.fn(), templateFromTeam: vi.fn() };
const templates = vi.fn();
vi.mock("../../api/adminTeams", () => ({ adminTeamsApi: teams }));
vi.mock("../../api/client", async (original) => ({ ...(await original<typeof import("../../api/client")>()), api: { allTeamTemplates: () => templates() } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); vi.restoreAllMocks(); });

const { TemplatesAdmin } = await import("./TemplatesAdmin");
const builtIn = { id: "b1", name: "Project", description: null, visibility: 1, channels: [{ name: "Plans", description: null }], builtIn: true };
const own = { id: "o1", name: "Store", description: "Shops", visibility: 1, channels: [{ name: "Orders", description: "Daily" }], builtIn: false,
  settings: { membersCanCreateUpdateChannels: false } };

function renderIt() {
  render(<QueryClientProvider client={new QueryClient()}><TemplatesAdmin /></QueryClientProvider>);
}

describe("team templates admin (T-051)", () => {
  it("lists built-in templates read-only and the organisation's own with edit and delete", async () => {
    templates.mockResolvedValue([builtIn, own]);
    teams.updateTemplate.mockResolvedValue(own);
    teams.deleteTemplate.mockResolvedValue({ deleted: true });
    vi.spyOn(window, "confirm").mockReturnValue(true);
    renderIt();
    expect(await screen.findByText("built-in")).toBeTruthy();
    expect(screen.getAllByRole("button", { name: "Edit" })).toHaveLength(1);
    fireEvent.click(screen.getByRole("button", { name: "Edit" }));
    expect((screen.getByLabelText("Channels") as HTMLTextAreaElement).value).toBe("Orders: Daily");
    fireEvent.change(screen.getByLabelText("Channels"), { target: { value: "Orders: Daily\nReturns" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    // The template's own settings go back unchanged.
    await waitFor(() => expect(teams.updateTemplate).toHaveBeenCalledWith("o1", { name: "Store", description: "Shops", visibility: 1,
      settings: { membersCanCreateUpdateChannels: false }, channels: [{ name: "Orders", description: "Daily" }, { name: "Returns", description: null }] }));
    fireEvent.click(screen.getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(teams.deleteTemplate).toHaveBeenCalledWith("o1"));
  });

  it("makes a new template, and one from an existing team", async () => {
    templates.mockResolvedValue([]);
    teams.createTemplate.mockResolvedValue(own);
    teams.list.mockResolvedValue([{ id: "t1", name: "Sales", visibility: 1, members: 3, owners: 1, channels: 2, archived: false, createdAt: "", deletedAt: null }]);
    teams.templateFromTeam.mockResolvedValue(own);
    vi.spyOn(window, "prompt").mockReturnValue("Sales template");
    renderIt();
    fireEvent.click(await screen.findByRole("button", { name: "New template" }));
    const save = screen.getByRole("button", { name: "Save" }) as HTMLButtonElement;
    expect(save.disabled).toBe(true);
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Clinic" } });
    fireEvent.change(screen.getByLabelText("Privacy"), { target: { value: "0" } });
    fireEvent.change(screen.getByLabelText("Channels"), { target: { value: "Front desk\n\nDoctors: on call" } });
    fireEvent.click(save);
    await waitFor(() => expect(teams.createTemplate).toHaveBeenCalledWith({ name: "Clinic", description: null, visibility: 0, settings: null,
      channels: [{ name: "Front desk", description: null }, { name: "Doctors", description: "on call" }] }));
    fireEvent.change(screen.getByRole("textbox", { name: "Make a template from a team" }), { target: { value: "Sa" } });
    fireEvent.click(await screen.findByRole("button", { name: "Make template" }));
    await waitFor(() => expect(teams.templateFromTeam).toHaveBeenCalledWith("t1", "Sales template"));
  });

  it("starts a new template from another one, built-in ones included", async () => {
    templates.mockResolvedValue([{ ...builtIn, settings: { membersCanManageTags: false } }]);
    teams.createTemplate.mockResolvedValue(own);
    renderIt();
    fireEvent.click(await screen.findByRole("button", { name: "New template from Project" }));
    expect((screen.getByLabelText("Name") as HTMLInputElement).value).toBe("Project (copy)");
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(teams.createTemplate).toHaveBeenCalledWith({ name: "Project (copy)", description: null, visibility: 1,
      settings: { membersCanManageTags: false }, channels: [{ name: "Plans", description: null }] }));
    expect(teams.updateTemplate).not.toHaveBeenCalled();
  });

  it("refuses more than 15 channels before sending", async () => {
    templates.mockResolvedValue([]);
    renderIt();
    fireEvent.click(await screen.findByRole("button", { name: "New template" }));
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Big" } });
    fireEvent.change(screen.getByLabelText("Channels"), { target: { value: Array.from({ length: 16 }, (_, i) => `C${i}`).join("\n") } });
    expect((screen.getByRole("button", { name: "Save" }) as HTMLButtonElement).disabled).toBe(true);
  });
});
