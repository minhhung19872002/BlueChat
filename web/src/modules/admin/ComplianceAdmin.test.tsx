import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const compliance = { policies: vi.fn(), preview: vi.fn(), createPolicy: vi.fn(), updatePolicy: vi.fn(), deletePolicy: vi.fn(), holds: vi.fn(), createHold: vi.fn(), updateHold: vi.fn(), releaseHold: vi.fn(), teams: vi.fn() };
const people = vi.fn();
vi.mock("../../api/compliance", async (original) => ({ ...(await original<typeof import("../../api/compliance")>()), complianceApi: compliance }));
vi.mock("../../api/client", async (original) => ({ ...(await original<typeof import("../../api/client")>()), api: { people: (q: string) => people(q) } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); vi.restoreAllMocks(); });

const { ComplianceAdmin } = await import("./ComplianceAdmin");

describe("retention and holds admin", () => {
  it("changes a retention policy, and turns it off and on (T-965)", async () => {
    const policy = { id: "r1", name: "Project", locations: 3, action: 1, days: 30, enabled: true, userIds: ["u1"], teamIds: ["t1"] };
    const named = { ...policy, people: [{ id: "u1", name: "Cy" }], teams: [{ id: "t1", name: "Legal" }] };
    compliance.policies.mockResolvedValue([named, { ...named, id: "r2", name: "Paused", enabled: false }]);
    compliance.preview.mockResolvedValue({ chatsAfterDays: null, chatMessages: 0, channelsAfterDays: null, channelMessages: 0 });
    compliance.holds.mockResolvedValue([]);
    compliance.updatePolicy.mockResolvedValue({});
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(true);
    render(<QueryClientProvider client={new QueryClient()}><ComplianceAdmin canEdit /></QueryClientProvider>);
    fireEvent.click((await screen.findAllByRole("button", { name: "Change the policy" }))[0]!);
    const form = screen.getByRole("form", { name: "Change the policy" });
    expect((form.querySelector("input") as HTMLInputElement).value).toBe("Project");
    fireEvent.change(within(form).getByRole("spinbutton"), { target: { value: "60" } });
    fireEvent.click(within(form).getByRole("button", { name: "Take Legal out of the policy" }));
    fireEvent.click(within(form).getByRole("button", { name: "Save the policy" }));
    await waitFor(() => expect(compliance.updatePolicy).toHaveBeenCalledWith({ ...policy, days: 60, teamIds: [] }));
    expect(await screen.findByRole("form", { name: "New retention policy" })).toBeTruthy();
    // Turning one off removes nothing, so it does not ask; turning on one that deletes asks.
    confirm.mockClear();
    fireEvent.click(screen.getByRole("button", { name: "Turn off" }));
    expect(confirm).not.toHaveBeenCalled();
    expect(compliance.updatePolicy).toHaveBeenLastCalledWith({ ...policy, enabled: false });
    expect(screen.getByText("off")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Turn on" }));
    expect(confirm).toHaveBeenCalledTimes(1);
    expect(compliance.updatePolicy).toHaveBeenLastCalledWith({ ...policy, id: "r2", name: "Paused", enabled: true });
  });

  it("changes who and what a hold keeps, and tells until when a released one still keeps (T-963, T-964)", async () => {
    compliance.policies.mockResolvedValue([]);
    compliance.preview.mockResolvedValue({ chatsAfterDays: null, chatMessages: 0, channelsAfterDays: null, channelMessages: 0 });
    compliance.holds.mockResolvedValue([
      { id: "h1", name: "Case 7", userIds: ["u1", "u2"], teamIds: ["t1"], createdAt: "2026-12-01T00:00:00Z", releasedAt: null, people: [{ id: "u1", name: "Cy" }, { id: "u2", name: "Di" }], teams: [{ id: "t1", name: "Legal" }] },
      { id: "h2", name: "Case 6", userIds: ["u3"], teamIds: [], createdAt: "2026-12-01T00:00:00Z", releasedAt: new Date().toISOString(), keptUntil: new Date(Date.now() + 86_400_000).toISOString(), people: [{ id: "u3", name: "Ed" }], teams: [] }]);
    compliance.updateHold.mockResolvedValue({});
    render(<QueryClientProvider client={new QueryClient()}><ComplianceAdmin canEdit /></QueryClientProvider>);
    expect(await screen.findByText("Cy, Di, Legal")).toBeTruthy();
    expect(screen.getByText(/^kept until /)).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Change the hold" }));
    const form = screen.getByRole("form", { name: "Change the hold" });
    fireEvent.change(form.querySelector("input")!, { target: { value: "Case 7b" } });
    fireEvent.click(within(form).getByRole("button", { name: "Take Di off the hold" }));
    fireEvent.click(within(form).getByRole("button", { name: "Save the hold" }));
    await waitFor(() => expect(compliance.updateHold).toHaveBeenCalledWith("h1", "Case 7b", ["u1"], ["t1"]));
    expect(await screen.findByRole("form", { name: "New legal hold" })).toBeTruthy();
  });

  it("counts what policies for some people or teams would remove even when nothing org-wide removes it (BUG-135)", async () => {
    compliance.policies.mockResolvedValue([{ id: "r1", name: "Project", locations: 2, action: 1, days: 1, enabled: true, userIds: [], teamIds: ["t1"] }]);
    compliance.preview.mockResolvedValue({ chatsAfterDays: null, chatMessages: 0, channelsAfterDays: null, channelMessages: 3, chatFilesAfterDays: null, chatFiles: 0,
      channelFilesAfterDays: null, channelFiles: 0 });
    compliance.holds.mockResolvedValue([]);
    render(<QueryClientProvider client={new QueryClient()}><ComplianceAdmin canEdit /></QueryClientProvider>);
    expect(await screen.findByText(/Chats: never removed\. Channel messages: 3 now, under policies for some people or teams\./)).toBeTruthy();
  });

  it("shows what would be removed, adds a policy after confirming, and holds people", async () => {
    compliance.policies.mockResolvedValue([{ id: "r1", name: "Keep 7 years", locations: 3, action: 0, days: 2555, enabled: true }]);
    compliance.preview.mockResolvedValue({ chatsAfterDays: 365, chatMessages: 42, channelsAfterDays: null, channelMessages: 0, chatFilesAfterDays: 30, chatFiles: 5,
      channelFilesAfterDays: null, channelFiles: 0 });
    compliance.holds.mockResolvedValue([]);
    compliance.createPolicy.mockResolvedValue({});
    compliance.createHold.mockResolvedValue({});
    people.mockResolvedValue([{ userId: "u1", displayName: "Cy", email: null, isGuest: false }]);
    vi.spyOn(window, "confirm").mockReturnValue(true);
    render(<QueryClientProvider client={new QueryClient()}><ComplianceAdmin canEdit /></QueryClientProvider>);
    expect(await screen.findByText(/Chats, Channel messages: Keep after 2,555 days · everyone/)).toBeTruthy();
    expect(await screen.findByText(/Chats: removed after 365 days \(42 now\)\. Channel messages: never removed/)).toBeTruthy();
    expect(screen.getByText(/Files in chats: removed after 30 days \(5 now\)\. Files in channels: never removed/)).toBeTruthy();

    const policyForm = screen.getByRole("form", { name: "New retention policy" });
    fireEvent.change(policyForm.querySelector("input")!, { target: { value: "Chats 1 year" } });
    fireEvent.click(screen.getByRole("checkbox", { name: "Files in chats" }));
    fireEvent.click(screen.getByRole("button", { name: "Add policy" }));
    await waitFor(() => expect(compliance.createPolicy).toHaveBeenCalledWith({ name: "Chats 1 year", locations: 5, action: 1, days: 365, enabled: true, userIds: [], teamIds: [] }));

    const holdForm = screen.getByRole("form", { name: "New legal hold" });
    fireEvent.change(holdForm.querySelector("input")!, { target: { value: "Case 7" } });
    fireEvent.change(within(holdForm).getByPlaceholderText("Type at least 2 letters"), { target: { value: "Cy" } });
    fireEvent.click(await screen.findByRole("button", { name: "Cy" }));
    compliance.teams.mockResolvedValue([{ id: "t1", name: "Legal", archived: false }]);
    fireEvent.change(within(holdForm).getByPlaceholderText("Find a team"), { target: { value: "Leg" } });
    fireEvent.click(await screen.findByRole("button", { name: "Legal" }));
    fireEvent.click(screen.getByRole("button", { name: "Put on hold" }));
    await waitFor(() => expect(compliance.createHold).toHaveBeenCalledWith("Case 7", ["u1"], ["t1"]));
  });
});
