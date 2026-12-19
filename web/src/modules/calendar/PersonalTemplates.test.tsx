import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string, values?: Record<string, string>) => values?.name ? `${key}:${values.name}` : key }) }));
const { api } = vi.hoisted(() => ({ api: { list: vi.fn(), createPersonal: vi.fn(), updatePersonal: vi.fn(), removePersonal: vi.fn() } }));
vi.mock("../../api/meetingTemplates", () => ({
  meetingTemplatesApi: api, MAX_PERSONAL_TEMPLATES: 40,
  personalValues: (options: Record<string, unknown>) => Object.fromEntries(Object.entries(options).filter(([key, value]) => key !== "labelId" && key !== "templateId" && value !== null)),
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { SaveAsTemplate, PersonalTemplatesDialog } = await import("./PersonalTemplates");
const wrap = (node: ReactNode) => <QueryClientProvider client={new QueryClient()}>{node}</QueryClientProvider>;
const org = { id: "o1", name: "Town", description: null, values: {}, locked: [], hidden: [], personal: false };
const mine = { id: "p1", name: "1:1", description: "Weekly", values: { reactions: false }, locked: [], hidden: [], personal: true };

describe("personal meeting templates (T-753)", () => {
  it("saves the meeting's options without its label as a new template, or into one of mine", async () => {
    api.list.mockResolvedValue([org, mine]);
    const options = { lobbyBypass: "Invited", reactions: false, labelId: "L1", templateId: null } as never;
    render(wrap(<SaveAsTemplate options={options} />));
    fireEvent.click(screen.getByRole("button", { name: "meetingTemplates.saveAs" }));
    fireEvent.change(screen.getByLabelText("meetingTemplates.name"), { target: { value: "Client" } });
    fireEvent.click(screen.getByRole("button", { name: "meetingTemplates.save" }));
    await waitFor(() => expect(api.createPersonal).toHaveBeenCalledWith("Client", null, { lobbyBypass: "Invited", reactions: false }));
    fireEvent.click(await screen.findByRole("button", { name: "meetingTemplates.saveAs" }));
    fireEvent.change(await screen.findByLabelText("meetingTemplates.saveTo"), { target: { value: "p1" } });
    expect((screen.getByLabelText("meetingTemplates.name") as HTMLInputElement).value).toBe("1:1");
    fireEvent.click(screen.getByRole("button", { name: "meetingTemplates.save" }));
    await waitFor(() => expect(api.updatePersonal).toHaveBeenCalledWith("p1", "1:1", "Weekly", { lobbyBypass: "Invited", reactions: false }));
  });

  it("lists only my templates, renames one and deletes one after the warning", async () => {
    api.list.mockResolvedValue([org, mine]);
    render(wrap(<PersonalTemplatesDialog onClose={vi.fn()} />));
    expect(await screen.findByText("1:1")).toBeTruthy();
    expect(screen.queryByText("Town")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "meetingTemplates.editOf:1:1" }));
    fireEvent.change(screen.getByLabelText("meetingTemplates.name"), { target: { value: "1:1 weekly" } });
    fireEvent.click(screen.getByRole("button", { name: "meetingTemplates.apply" }));
    await waitFor(() => expect(api.updatePersonal).toHaveBeenCalledWith("p1", "1:1 weekly", "Weekly", { reactions: false }));
    fireEvent.click(await screen.findByRole("button", { name: "meetingTemplates.deleteOf:1:1" }));
    expect(screen.getByRole("alert").textContent).toBe("meetingTemplates.deleteConfirm");
    fireEvent.click(screen.getByRole("button", { name: "meetingTemplates.delete" }));
    await waitFor(() => expect(api.removePersonal).toHaveBeenCalledWith("p1"));
  });
});
