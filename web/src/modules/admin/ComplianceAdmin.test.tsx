import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const compliance = { policies: vi.fn(), preview: vi.fn(), createPolicy: vi.fn(), updatePolicy: vi.fn(), deletePolicy: vi.fn(), holds: vi.fn(), createHold: vi.fn(), releaseHold: vi.fn(), teams: vi.fn() };
const people = vi.fn();
vi.mock("../../api/compliance", async (original) => ({ ...(await original<typeof import("../../api/compliance")>()), complianceApi: compliance }));
vi.mock("../../api/client", async (original) => ({ ...(await original<typeof import("../../api/client")>()), api: { people: (q: string) => people(q) } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); vi.restoreAllMocks(); });

const { ComplianceAdmin } = await import("./ComplianceAdmin");

describe("retention and holds admin", () => {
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
    expect(await screen.findByText(/Chats, Channel messages: Keep after 2555 days · everyone/)).toBeTruthy();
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
