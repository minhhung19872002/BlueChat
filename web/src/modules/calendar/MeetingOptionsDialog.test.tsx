import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { Meeting } from "../../api/meetings";
import { MeetingOptionsDialog } from "./MeetingOptionsDialog";

const { options, setOptions, cartLink } = vi.hoisted(() => ({ options: vi.fn(), setOptions: vi.fn(), cartLink: vi.fn() }));
vi.mock("../../api/meetings", () => ({
  meetingsApi: { options: () => options(), setOptions: (...args: unknown[]) => setOptions(...args), cartLink: (id: string) => cartLink(id) },
}));
const session = vi.hoisted(() => ({ me: {} as Record<string, unknown> }));
vi.mock("../../store/session", () => ({ useSession: (pick: (state: typeof session) => unknown) => pick(session) }));
vi.mock("../chat/PollDrafts", () => ({ PollDrafts: () => null }));
const { themes, labels, templates } = vi.hoisted(() => ({ themes: vi.fn(), labels: vi.fn(), templates: vi.fn() }));
vi.mock("../../api/meetingTemplates", () => ({ meetingTemplatesApi: { ofMeeting: () => templates() } }));
vi.mock("../../api/meetingLabels", () => ({ meetingLabelsApi: { list: () => labels() } }));
vi.mock("../../api/meetingThemes", () => ({ meetingThemesApi: { list: () => themes() } }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(() => { cleanup(); themes.mockReset(); labels.mockReset(); templates.mockReset(); });
beforeEach(() => { themes.mockResolvedValue([]); labels.mockResolvedValue([]); templates.mockResolvedValue(null); });

const base = { lobbyBypass: "Organization", presenters: "Specific", presenterIds: [], attendeeMic: true, attendeeCamera: true, chat: "On",
  reactions: true, recordAutomatically: false, locked: false, hideAttendeeNames: false, allowForwarding: true, qaModerated: false, coOrganizerIds: [] };
const meeting = { id: "m1", title: "Review", organizerId: "me", invitees: [] } as unknown as Meeting;
const open = () => render(<QueryClientProvider client={new QueryClient()}><MeetingOptionsDialog meeting={meeting} me="me" onClose={() => undefined} /></QueryClientProvider>);

describe("meeting options: hidden attendee names (T-507)", () => {
  it("keep chosen presenters while names are hidden, and say what stays visible", async () => {
    options.mockResolvedValue(base);
    open();
    const hide = await screen.findByLabelText("meetingOptions.hideAttendeeNames") as HTMLInputElement;
    expect(hide.disabled).toBe(false);
    fireEvent.click(hide);
    expect(screen.getByText("meetingOptions.hideAttendeeNamesNote")).toBeTruthy();
    expect((screen.getByRole("option", { name: "meetingOptions.presenters_Everyone" }) as HTMLOptionElement).disabled).toBe(true);
  });

  it("cannot be turned off once saved on, nor on with everyone presenting", async () => {
    options.mockResolvedValue({ ...base, hideAttendeeNames: true });
    open();
    expect((await screen.findByLabelText("meetingOptions.hideAttendeeNames") as HTMLInputElement).disabled).toBe(true);
    cleanup();
    options.mockResolvedValue({ ...base, presenters: "Everyone" });
    open();
    expect((await screen.findByLabelText("meetingOptions.hideAttendeeNames") as HTMLInputElement).disabled).toBe(true);
  });
});

describe("meeting options: language interpretation (T-597)", () => {
  it("copies the CART captioner's link once Provide CART captions is saved on (T-793)", async () => {
    options.mockResolvedValue({ ...base, cartCaptions: true });
    cartLink.mockResolvedValue("https://chat.test/api/v1/cart/abc");
    const writeText = vi.fn(() => Promise.resolve());
    Object.defineProperty(navigator, "clipboard", { value: { writeText }, configurable: true });
    open();
    expect((await screen.findByLabelText("meetingOptions.cartCaptions") as HTMLInputElement).checked).toBe(true);
    fireEvent.click(screen.getByRole("button", { name: "meetingOptions.cartCopyLink" }));
    expect(await screen.findByText("meetingOptions.cartCopied")).toBeTruthy();
    expect(cartLink).toHaveBeenCalledWith("m1");
    expect(writeText).toHaveBeenCalledWith("https://chat.test/api/v1/cart/abc");
  });

  it("offers no CART captions when my meeting policy says Disabled (T-797)", async () => {
    options.mockResolvedValue(base);
    session.me = { cartCaptions: false };
    try {
      open();
      expect(await screen.findByLabelText("meetingOptions.attendanceReport")).toBeTruthy();
      expect(screen.queryByLabelText("meetingOptions.cartCaptions")).toBeNull();
    } finally {
      session.me = {};
    }
  });

  it("offers no language interpretation when my meeting policy turns it off (T-770)", async () => {
    options.mockResolvedValue(base);
    session.me = { interpretation: false };
    try {
      open();
      expect(await screen.findByLabelText("meetingOptions.attendanceReport")).toBeTruthy();
      expect(screen.queryByLabelText("meetingOptions.interpretation")).toBeNull();
    } finally {
      session.me = {};
    }
  });

  it("picks interpreters among the invitees, not the organiser, each with the language spoken and the one interpreted into", async () => {
    setOptions.mockResolvedValue(undefined);
    options.mockResolvedValue(base);
    const invited = { ...meeting, invitees: [{ userId: "me", displayName: "Me" }, { userId: "lan", displayName: "Lan" }] } as unknown as Meeting;
    render(<QueryClientProvider client={new QueryClient()}><MeetingOptionsDialog meeting={invited} me="me" onClose={() => undefined} /></QueryClientProvider>);
    fireEvent.click(await screen.findByLabelText("meetingOptions.interpretation"));
    fireEvent.click(screen.getByRole("button", { name: "meetingOptions.interpreterAdd" }));
    const who = screen.getByLabelText("meetingOptions.interpreter") as HTMLSelectElement;
    expect([...who.options].map((o) => o.textContent)).toEqual(["meetingOptions.interpreterPick", "Lan"]);
    fireEvent.change(screen.getByLabelText("meetingOptions.interpretTo"), { target: { value: "fr" } });
    fireEvent.click(screen.getByRole("button", { name: "meetingOptions.save" }));
    await vi.waitFor(() => expect(setOptions).toHaveBeenCalled());
    expect(setOptions.mock.calls[0]![1]).toMatchObject({ interpretation: true, interpreters: [{ userId: "lan", from: "en", to: "fr" }] });
  });
});

describe("meeting options: meeting theme (T-606)", () => {
  it("is on with the organisation's first theme, and the organiser applies another or none", async () => {
    options.mockResolvedValue(base);
    setOptions.mockResolvedValue(base);
    themes.mockResolvedValue([{ id: "t1", name: "Blue", color: "#1d4ed8", logo: true, image: false }, { id: "t2", name: "Green", color: "#14532d", logo: false, image: false }]);
    open();
    const toggle = await screen.findByLabelText("meetingOptions.theme") as HTMLInputElement;
    expect(toggle.checked).toBe(true);
    const applied = screen.getByLabelText("meetingOptions.appliedTheme") as HTMLSelectElement;
    expect(applied.value).toBe("t1");
    fireEvent.change(applied, { target: { value: "t2" } });
    fireEvent.click(screen.getByRole("button", { name: "meetingOptions.save" }));
    await vi.waitFor(() => expect(setOptions).toHaveBeenCalled());
    expect(setOptions.mock.calls.at(-1)?.[1]).toMatchObject({ themeId: "t2" });
    fireEvent.click(toggle);
    expect(screen.queryByLabelText("meetingOptions.appliedTheme")).toBeNull();
  });

  it("is not offered when the organisation has no themes", async () => {
    options.mockResolvedValue(base);
    open();
    await screen.findByLabelText("meetingOptions.hideAttendeeNames");
    expect(screen.queryByLabelText("meetingOptions.theme")).toBeNull();
  });
});

describe("meeting options: sensitivity label (T-607)", () => {
  it("applies a label's settings and locks them, leaving the rest to the organiser", async () => {
    options.mockResolvedValue(base);
    setOptions.mockResolvedValue(base);
    labels.mockResolvedValue([{ id: "l1", name: "Confidential", description: null, default: false,
      settings: { lobbyBypass: "Organizers", recorders: "NoOne", preventCopying: true } }]);
    open();
    const sensitivity = await screen.findByLabelText("meetingOptions.label") as HTMLSelectElement;
    fireEvent.change(sensitivity, { target: { value: "l1" } });
    expect(screen.getByRole("note").textContent).toBe("meetingOptions.labelLocked");
    const lobby = screen.getByLabelText("meetingOptions.lobbyBypass") as HTMLSelectElement;
    expect(lobby.disabled).toBe(true);
    expect(lobby.value).toBe("Organizers");
    expect((screen.getByLabelText("meetingOptions.recorders") as HTMLSelectElement).disabled).toBe(true);
    expect((screen.getByLabelText("meetingOptions.preventCopying") as HTMLInputElement).checked).toBe(true);
    expect((screen.getByLabelText("meetingOptions.preventCopying") as HTMLInputElement).disabled).toBe(true);
    expect((screen.getByLabelText("meetingOptions.reactions") as HTMLInputElement).disabled).toBe(false);
    fireEvent.click(screen.getByRole("button", { name: "meetingOptions.save" }));
    await vi.waitFor(() => expect(setOptions).toHaveBeenCalled());
    expect(setOptions.mock.calls.at(-1)?.[1]).toMatchObject({ labelId: "l1", lobbyBypass: "Organizers", recorders: "NoOne", preventCopying: true, allowForwarding: false });
    fireEvent.change(sensitivity, { target: { value: "" } });
    expect((screen.getByLabelText("meetingOptions.lobbyBypass") as HTMLSelectElement).disabled).toBe(false);
  });
});

describe("meeting options: a meeting scheduled with a template (T-608)", () => {
  it("locks what the template locks and hides what it hides", async () => {
    options.mockResolvedValue({ ...base, templateId: "t1", lobbyBypass: "Invited" });
    templates.mockResolvedValue({ id: "t1", name: "Client call", description: null, values: { lobbyBypass: "Invited", reactions: false, chat: "Off" },
      locked: ["lobbyBypass", "chat"], hidden: ["reactions"] });
    open();
    expect((await screen.findByRole("note")).textContent).toBe("meetingOptions.templateNote");
    expect((screen.getByLabelText("meetingOptions.lobbyBypass") as HTMLSelectElement).disabled).toBe(true);
    expect((screen.getByLabelText("meetingOptions.chat") as HTMLSelectElement).disabled).toBe(true);
    expect(screen.queryByLabelText("meetingOptions.reactions")).toBeNull();
    expect((screen.getByLabelText("meetingOptions.attendeeMic") as HTMLInputElement).disabled).toBe(false);
  });
});

describe("meeting options: a meeting policy without reactions (T-614)", () => {
  it("keeps reactions off in the meetings I organise", async () => {
    options.mockResolvedValue({ ...base, reactions: false });
    session.me = { meetingReactions: false };
    open();
    expect((await screen.findByLabelText("meetingOptions.reactions") as HTMLInputElement).disabled).toBe(true);
    session.me = {};
  });
});

describe("meeting options: attendance reports fixed by my meeting policy (T-617)", () => {
  it("locks the switch when the policy keeps reports on or off", async () => {
    options.mockResolvedValue({ ...base, attendanceReport: true });
    session.me = { engagementReport: "ForceEnabled" };
    open();
    expect((await screen.findByLabelText("meetingOptions.attendanceReport") as HTMLInputElement).disabled).toBe(true);
    session.me = {};
  });
});

describe("event options: attendance reports fixed by my events policy (T-646)", () => {
  it("locks the switch for a webinar or town hall only when the events policy forces it, whatever the meeting policy says", async () => {
    options.mockResolvedValue({ ...base, attendanceReport: false });
    const webinar = { ...meeting, type: 4 } as Meeting;
    const openEvent = (m: Meeting) => render(<QueryClientProvider client={new QueryClient()}><MeetingOptionsDialog meeting={m} me="me" onClose={() => undefined} /></QueryClientProvider>);
    session.me = { engagementReport: "Disabled", eventEngagementReport: "Disabled" };
    openEvent(webinar);
    expect((await screen.findByLabelText("meetingOptions.attendanceReport") as HTMLInputElement).disabled).toBe(false);
    cleanup();
    session.me = { engagementReport: "Enabled", eventEngagementReport: "ForceDisabled" };
    openEvent({ ...meeting, type: 5 } as Meeting);
    expect((await screen.findByLabelText("meetingOptions.attendanceReport") as HTMLInputElement).disabled).toBe(true);
    session.me = {};
  });
});

describe("webinar options: registrants bypass the lobby (T-651)", () => {
  it("offers the switch for a webinar only", async () => {
    options.mockResolvedValue({ ...base });
    const openAs = (m: Meeting) => render(<QueryClientProvider client={new QueryClient()}><MeetingOptionsDialog meeting={m} me="me" onClose={() => undefined} /></QueryClientProvider>);
    openAs({ ...meeting, type: 4 } as Meeting);
    expect((await screen.findByLabelText("meetingOptions.registrantsBypassLobby") as HTMLInputElement).checked).toBe(false);
    cleanup();
    openAs(meeting);
    await screen.findByLabelText("meetingOptions.rejectLobby");
    expect(screen.queryByLabelText("meetingOptions.registrantsBypassLobby")).toBeNull();
  });
});

describe("town hall options: the attendee chat (T-647)", () => {
  it("offers the switch for a town hall only, locked off when my events policy does not allow it", async () => {
    options.mockResolvedValue({ ...base, attendeeChat: false });
    const openAs = (m: Meeting) => render(<QueryClientProvider client={new QueryClient()}><MeetingOptionsDialog meeting={m} me="me" onClose={() => undefined} /></QueryClientProvider>);
    openAs({ ...meeting, type: 5 } as Meeting);
    expect((await screen.findByLabelText("meetingOptions.attendeeChat") as HTMLInputElement).disabled).toBe(false);
    cleanup();
    openAs(meeting);
    await screen.findByLabelText("meetingOptions.attendanceReport");
    expect(screen.queryByLabelText("meetingOptions.attendeeChat")).toBeNull();
    cleanup();
    session.me = { townhallChat: false };
    options.mockResolvedValue({ ...base, attendeeChat: true });
    openAs({ ...meeting, type: 5 } as Meeting);
    expect((await screen.findByLabelText("meetingOptions.attendeeChat") as HTMLInputElement).disabled).toBe(true);
    session.me = {};
  });
});

describe("meeting options: no Q&A and no copy prevention by my meeting policy (T-619, T-620)", () => {
  it("locks both switches", async () => {
    options.mockResolvedValue({ ...base, qaOff: true, preventCopying: false });
    session.me = { copyRestriction: false, meetingQa: false };
    open();
    expect((await screen.findByLabelText("meetingOptions.qaOff") as HTMLInputElement).disabled).toBe(true);
    expect((screen.getByLabelText("meetingOptions.preventCopying") as HTMLInputElement).disabled).toBe(true);
    session.me = {};
  });
});

describe("meeting options: recording as my meeting policy says (T-624, T-625)", () => {
  it("hides automatic recording and locks who records", async () => {
    options.mockResolvedValue({ ...base, recorders: "Organizers" });
    session.me = { autoRecording: false, chooseRecorders: false };
    open();
    expect((await screen.findByLabelText("meetingOptions.recorders") as HTMLSelectElement).disabled).toBe(true);
    expect(screen.queryByLabelText("meetingOptions.recordAutomatically")).toBeNull();
    session.me = {};
  });

  it("hides automatic recording when my policy does not let me record (T-826)", async () => {
    options.mockResolvedValue(base);
    session.me = { cloudRecording: false };
    open();
    await screen.findByLabelText("meetingOptions.recorders");
    expect(screen.queryByLabelText("meetingOptions.recordAutomatically")).toBeNull();
    session.me = {};
  });
});

describe("meeting options: hidden names not offered by my meeting policy (T-626)", () => {
  it("locks the switch while names are shown", async () => {
    options.mockResolvedValue({ ...base, presenters: "Organizers" });
    session.me = { hideAttendeeNames: false };
    open();
    expect((await screen.findByLabelText("meetingOptions.hideAttendeeNames") as HTMLInputElement).disabled).toBe(true);
    session.me = {};
  });
});

describe("meeting options: watermarks my meeting policy does not allow (T-627)", () => {
  it("locks the video watermark and leaves the shared content one", async () => {
    options.mockResolvedValue(base);
    session.me = { watermarkVideo: false };
    open();
    expect((await screen.findByLabelText("meetingOptions.watermarkVideo") as HTMLInputElement).disabled).toBe(true);
    expect((screen.getByLabelText("meetingOptions.watermarkSharedContent") as HTMLInputElement).disabled).toBe(false);
    session.me = {};
  });
});

describe("meeting options: editing display names only with my meeting policy (T-664)", () => {
  it("offers the switch only when the policy turns it on, which is off by default", async () => {
    options.mockResolvedValue(base);
    session.me = {};
    const first = open();
    await screen.findByLabelText("meetingOptions.attendeeMic");
    expect(screen.queryByLabelText("meetingOptions.letPeopleEditName")).toBeNull();
    first.unmount();
    session.me = { participantNameChange: true };
    open();
    expect((await screen.findByLabelText("meetingOptions.letPeopleEditName") as HTMLInputElement).disabled).toBe(false);
    session.me = {};
  });
});

describe("meeting options: guest verification turned off by my meeting policy (T-668)", () => {
  it("hides the switch when the policy turns anonymous authentication off", async () => {
    options.mockResolvedValue(base);
    session.me = { guestVerification: false };
    open();
    await screen.findByLabelText("meetingOptions.attendeeMic");
    expect(screen.queryByLabelText("meetingOptions.verifyGuests")).toBeNull();
    session.me = {};
  });
});
