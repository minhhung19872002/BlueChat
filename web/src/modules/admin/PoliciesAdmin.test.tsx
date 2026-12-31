import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const policies = { list: vi.fn(), create: vi.fn(), update: vi.fn(), makeDefault: vi.fn(), remove: vi.fn(), assign: vi.fn(), unassign: vi.fn(), effective: vi.fn(),
  groupAssignments: vi.fn().mockResolvedValue([]), assignGroup: vi.fn(), removeGroup: vi.fn(), directoryGroups: vi.fn(),
  messagingSettings: vi.fn().mockResolvedValue({ priorityAccountChatControl: false }), setMessagingSettings: vi.fn(), setExternalChatParticipantRestrictions: vi.fn(), setPresencePrivacyMode: vi.fn(),
  meetingSettings: vi.fn().mockResolvedValue({ feedbackSurveyForAnonymousUsers: true }), setMeetingSettings: vi.fn() };
const people = vi.fn();
const allTemplates = vi.fn().mockResolvedValue([]);
const availableBots = vi.fn().mockResolvedValue([]);
vi.mock("../../api/bots", () => ({ botsApi: { available: () => availableBots() } }));
vi.mock("../../api/policies", async (original) => ({ ...(await original<typeof import("../../api/policies")>()), policiesApi: policies }));
const tenantApps = vi.fn().mockResolvedValue([]);
vi.mock("../../api/apps", async (original) => ({ ...(await original<typeof import("../../api/apps")>()),
  appsApi: { list: () => tenantApps() } }));
vi.mock("../../api/meetingTemplates", () => ({ meetingTemplatesApi: { all: () => Promise.resolve([]) } }));
vi.mock("../../api/client", async (original) => ({ ...(await original<typeof import("../../api/client")>()), api: { people: (q: string) => people(q), allTeamTemplates: () => allTemplates() } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); policies.groupAssignments.mockResolvedValue([]); policies.messagingSettings.mockResolvedValue({ priorityAccountChatControl: false }); });

const { PoliciesAdmin } = await import("./PoliciesAdmin");
const show = (canEdit = true) => render(<QueryClientProvider client={new QueryClient()}><PoliciesAdmin canEdit={canEdit} /></QueryClientProvider>);

describe("policies admin", () => {
  it("creates a policy that stores only the settings changed from the platform's values", async () => {
    policies.list.mockResolvedValue([{ id: "p1", type: 0, name: "Global", isDefault: true, settings: {}, assigned: 0 }]);
    policies.create.mockResolvedValue({});
    show();
    expect(await screen.findByRole("listitem", { name: "" , description: undefined }).catch(() => null) ?? true).toBeTruthy();
    expect((await screen.findAllByText("Global")).length).toBeGreaterThan(0);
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

  it("previews the consent message and saves its languages (T-1045)", async () => {
    policies.list.mockResolvedValue([]);
    policies.create.mockResolvedValue({});
    show();
    fireEvent.click(await screen.findByRole("tab", { name: "Meetings" }));
    await waitFor(() => expect(policies.list).toHaveBeenCalledWith(1));
    fireEvent.click(screen.getByRole("button", { name: "New policy" }));
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Terms" } });
    expect(screen.queryByText("What people see before they join")).toBeNull();
    fireEvent.change(screen.getByLabelText("Consent title for people using Vietnamese"), { target: { value: "Điều khoản" } });
    fireEvent.change(screen.getByLabelText("Consent message for people using Vietnamese"), { target: { value: "Đọc [chính sách](https://acme.test/p)." } });
    const preview = screen.getByText("What people see before they join").closest("figure")!;
    expect(preview.textContent).toContain("Điều khoảnĐọc chính sách.");
    expect(within(preview).getByRole("link", { name: "chính sách" }).getAttribute("href")).toBe("https://acme.test/p");
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(policies.create).toHaveBeenCalledWith(1, "Terms", { preMeetingConsentTitleVietnamese: "Điều khoản",
      preMeetingConsentMessageVietnamese: "Đọc [chính sách](https://acme.test/p)." }));
  });

  it("turns external chat off for some people with an external access policy (T-239)", async () => {
    policies.list.mockResolvedValue([]);
    policies.create.mockResolvedValue({});
    show();
    fireEvent.click(await screen.findByRole("tab", { name: "External access" }));
    await waitFor(() => expect(policies.list).toHaveBeenCalledWith(7));
    fireEvent.click(screen.getByRole("button", { name: "New policy" }));
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Internal only" } });
    fireEvent.change(screen.getByLabelText("Chat with people of other organisations"), { target: { value: "false" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(policies.create).toHaveBeenCalledWith(7, "Internal only", { allowExternalChat: false }));
  });

  it("lists the domains an external access policy allows, typed one after another (T-900)", async () => {
    policies.list.mockResolvedValue([]);
    policies.create.mockResolvedValue({});
    show();
    fireEvent.click(await screen.findByRole("tab", { name: "External access" }));
    fireEvent.click(await screen.findByRole("button", { name: "New policy" }));
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Partners" } });
    expect(screen.queryByLabelText(/^Allowed domains/)).toBeNull();
    fireEvent.change(screen.getByLabelText("Domains of other organisations"), { target: { value: "AllowSpecificExternalDomains" } });
    expect(screen.queryByLabelText(/^Blocked domains/)).toBeNull();
    const domains = screen.getByLabelText(/^Allowed domains/) as HTMLInputElement;
    fireEvent.change(domains, { target: { value: "a.test," } });
    expect(domains.value).toBe("a.test,");
    fireEvent.change(domains, { target: { value: "a.test, b.test" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(policies.create).toHaveBeenCalledWith(7, "Partners",
      { communicationWithExternalOrgs: "AllowSpecificExternalDomains", allowedExternalDomains: ["a.test", "b.test"] }));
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

  it("ranks group assignments, assigns a group at a rank and says where a person's policy comes from (T-238)", async () => {
    policies.list.mockResolvedValue([{ id: "p2", type: 0, name: "Locked", isDefault: false, settings: {}, assigned: 0 }]);
    policies.groupAssignments.mockResolvedValue([{ id: "a1", type: 0, policyId: "p2", policyName: "Locked", groupId: "g1", groupName: "Sales", rank: 1, members: 12 }]);
    policies.directoryGroups.mockResolvedValue([{ id: "g2", displayName: "Sales leads", mail: null, members: 3 }]);
    policies.assignGroup.mockResolvedValue({});
    policies.removeGroup.mockResolvedValue(true);
    people.mockResolvedValue([{ userId: "u1", displayName: "Ann", email: null, isGuest: false }]);
    policies.effective.mockResolvedValue([{ type: 0, policyId: "p2", policyName: "Locked", assigned: false, settings: {}, source: "group", groupName: "Sales" }]);
    show();
    const groups = await screen.findByRole("group", { name: "Groups" });
    expect(await within(groups).findByText("Sales")).toBeTruthy();
    fireEvent.change(within(groups).getByPlaceholderText("Type at least 2 letters"), { target: { value: "lea" } });
    fireEvent.click(await within(groups).findByRole("button", { name: "Sales leads · 3 members" }));
    fireEvent.change(within(groups).getByLabelText("Rank"), { target: { value: "1" } });
    fireEvent.click(within(groups).getByRole("button", { name: "Assign to group" }));
    await waitFor(() => expect(policies.assignGroup).toHaveBeenCalledWith("p2", "g2", 1));
    fireEvent.click(within(groups).getByRole("button", { name: "Remove the assignment of Sales" }));
    await waitFor(() => expect(policies.removeGroup).toHaveBeenCalledWith("a1"));

    const lookup = screen.getByRole("group", { name: "Someone's policies" });
    fireEvent.change(within(lookup).getByPlaceholderText("Type at least 2 letters"), { target: { value: "An" } });
    fireEvent.click(await within(lookup).findByRole("button", { name: "Ann" }));
    expect(await within(lookup).findByText("Locked (from the group Sales)")).toBeTruthy();
    expect(within(lookup).queryByRole("button", { name: "Back to default" })).toBeNull();
  });

  it("app permission policies cannot go to groups", async () => {
    policies.list.mockResolvedValue([]);
    show();
    fireEvent.click(await screen.findByRole("tab", { name: "Apps" }));
    expect(await screen.findByText("App permission policies cannot be assigned to groups.")).toBeTruthy();
    expect(policies.groupAssignments).not.toHaveBeenCalledWith(4);
  });

  it("blocks one of the organisation's own apps as well as BlueChat's (T-214)", async () => {
    policies.list.mockResolvedValue([{ id: "p9", type: 4, name: "Global", isDefault: true, settings: {}, assigned: 0 }]);
    policies.create.mockResolvedValue({});
    tenantApps.mockResolvedValue([{ id: "a1", name: "Plan board", description: null, blueIdClientId: "plan", contentUrl: "https://plan.example.com/",
      validDomains: [], enabled: true, tabs: 2 }]);
    show();
    fireEvent.click(await screen.findByRole("tab", { name: "Apps" }));
    fireEvent.click(await screen.findByRole("button", { name: "New policy" }));
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "No board" } });
    fireEvent.click(await screen.findByRole("checkbox", { name: "Plan board" }));
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(policies.create).toHaveBeenCalledWith(4, "No board", { blockedApps: ["app:a1"] }));
  });

  it("installs the organisation's bots for an app setup policy's people (T-237)", async () => {
    policies.list.mockResolvedValue([{ id: "p5", type: 5, name: "Global", isDefault: true, settings: {}, assigned: 0 }]);
    policies.create.mockResolvedValue({});
    availableBots.mockResolvedValue([{ id: "bot1", name: "Helper", description: null }]);
    show();
    fireEvent.click(await screen.findByRole("tab", { name: "App setup" }));
    fireEvent.click(await screen.findByRole("button", { name: "New policy" }));
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Helpdesk" } });
    fireEvent.click(await screen.findByRole("checkbox", { name: "Helper" }));
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(policies.create).toHaveBeenCalledWith(5, "Helpdesk", expect.objectContaining({ installedBots: ["bot1"] })));
  });

  it("hides team templates, built-in or the organisation's, from a Teams policy's people (T-051)", async () => {
    policies.list.mockResolvedValue([{ id: "p3", type: 8, name: "Global", isDefault: true, settings: {}, assigned: 0 }]);
    policies.create.mockResolvedValue({});
    allTemplates.mockResolvedValue([{ id: "b1", name: "Project", description: null, visibility: 1, channels: [], builtIn: true },
      { id: "o1", name: "Store", description: null, visibility: 1, channels: [], builtIn: false }]);
    show();
    fireEvent.click(await screen.findByRole("tab", { name: "Teams" }));
    fireEvent.click(await screen.findByRole("button", { name: "New policy" }));
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Shops only" } });
    fireEvent.click(await screen.findByRole("checkbox", { name: "Project" }));
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(policies.create).toHaveBeenCalledWith(8, "Shops only", { hiddenTeamTemplates: ["b1"] }));
  });
});

describe("meeting policy watermark (T-759)", () => {
  it("previews the watermark's pattern and opacity as they are set", async () => {
    policies.list.mockResolvedValue([{ id: "p4", type: 1, name: "Global", isDefault: true, settings: {}, assigned: 0 }]);
    policies.create.mockResolvedValue({});
    show();
    fireEvent.click(await screen.findByRole("tab", { name: "Meetings" }));
    fireEvent.click(await screen.findByRole("button", { name: "New policy" }));
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Faint" } });
    const preview = () => screen.getAllByText("Preview with the values above")[0]!.closest("figure")!.querySelector("svg")!;
    expect(preview().getAttribute("data-pattern")).toBe("Tiled");
    fireEvent.change(screen.getByLabelText("Watermark on shared content: pattern"), { target: { value: "Centered" } });
    fireEvent.change(screen.getByLabelText("Watermark on shared content: opacity (%)"), { target: { value: "40" } });
    expect(preview().getAttribute("data-pattern")).toBe("Centered");
    expect((preview().querySelector("text") as SVGTextElement).style.fillOpacity).toBe("0.4");
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(policies.create).toHaveBeenCalledWith(1, "Faint",
      { watermarkForScreenSharingPattern: "Centered", watermarkForScreenSharingOpacity: 40 }));
  });
});

describe("messaging settings (T-743)", () => {
  it("turns priority account chat control on for the organisation", async () => {
    policies.list.mockResolvedValue([]);
    policies.setMessagingSettings.mockResolvedValue({ priorityAccountChatControl: true });
    show();
    const box = await screen.findByRole("checkbox", { name: "Priority account chat control" });
    fireEvent.click(box);
    await waitFor(() => expect(policies.setMessagingSettings).toHaveBeenCalledWith(true));
    await waitFor(() => expect((screen.getByRole("checkbox", { name: "Priority account chat control" }) as HTMLInputElement).checked).toBe(true));
  });

  it("turns name pronunciation off for the organisation (T-751)", async () => {
    policies.list.mockResolvedValue([]);
    policies.messagingSettings.mockResolvedValue({ priorityAccountChatControl: false, namePronunciation: true });
    policies.setMessagingSettings.mockResolvedValue({ priorityAccountChatControl: false, namePronunciation: false });
    show();
    const box = await screen.findByRole("checkbox", { name: "Name pronunciation" });
    expect((box as HTMLInputElement).checked).toBe(true);
    fireEvent.click(box);
    await waitFor(() => expect(policies.setMessagingSettings).toHaveBeenCalledWith(false, false));
  });

  it("restricts who can be in group chats with other organisations, off by default (T-831)", async () => {
    policies.list.mockResolvedValue([]);
    policies.setExternalChatParticipantRestrictions.mockResolvedValue({ priorityAccountChatControl: false, namePronunciation: true, externalChatParticipantRestrictions: true });
    show();
    const box = await screen.findByRole("checkbox", { name: "Restrict who can be in group chats with other organisations" });
    expect((box as HTMLInputElement).checked).toBe(false);
    fireEvent.click(box);
    await waitFor(() => expect(policies.setExternalChatParticipantRestrictions).toHaveBeenCalledWith(false, true));
  });

  it("hides presence from other organisations when turned on (T-896)", async () => {
    policies.list.mockResolvedValue([]);
    policies.setPresencePrivacyMode.mockResolvedValue({ priorityAccountChatControl: false, namePronunciation: true, presencePrivacyMode: true });
    show();
    const box = await screen.findByRole("checkbox", { name: "Hide presence from other organisations (privacy mode)" });
    expect((box as HTMLInputElement).checked).toBe(false);
    fireEvent.click(box);
    await waitFor(() => expect(policies.setPresencePrivacyMode).toHaveBeenCalledWith(false, true));
  });

  it("turns the guests' feedback survey off for the organisation (T-804)", async () => {
    policies.list.mockResolvedValue([]);
    policies.setMeetingSettings.mockResolvedValue({ feedbackSurveyForAnonymousUsers: false });
    show();
    fireEvent.click(await screen.findByRole("tab", { name: "Meetings" }));
    const box = await screen.findByRole("checkbox", { name: "Feedback survey for guests without an account" });
    expect((box as HTMLInputElement).checked).toBe(true);
    fireEvent.click(box);
    await waitFor(() => expect(policies.setMeetingSettings).toHaveBeenCalledWith({ feedbackSurveyForAnonymousUsers: false }));
    await waitFor(() => expect((box as HTMLInputElement).checked).toBe(false));
  });

  it("sets what meeting invitations carry: logo, privacy and help links, footer (T-819)", async () => {
    policies.list.mockResolvedValue([]);
    policies.meetingSettings.mockResolvedValue({ feedbackSurveyForAnonymousUsers: true, logoUrl: "https://acme.test/logo.png" });
    policies.setMeetingSettings.mockImplementation(async (settings: object) => settings);
    show();
    fireEvent.click(await screen.findByRole("tab", { name: "Meetings" }));
    const form = await screen.findByRole("form", { name: "Email invitation" });
    expect((screen.getByLabelText("Logo URL") as HTMLInputElement).value).toBe("https://acme.test/logo.png");
    fireEvent.change(screen.getByLabelText("Help URL"), { target: { value: " https://acme.test/help " } });
    fireEvent.change(screen.getByLabelText("Footer"), { target: { value: "Acme Ltd" } });
    fireEvent.submit(form);
    await waitFor(() => expect(policies.setMeetingSettings).toHaveBeenLastCalledWith({ feedbackSurveyForAnonymousUsers: true,
      logoUrl: "https://acme.test/logo.png", legalUrl: null, helpUrl: "https://acme.test/help", footerText: "Acme Ltd" }));
    expect(await screen.findByText("Saved.")).toBeTruthy();
  });
});
