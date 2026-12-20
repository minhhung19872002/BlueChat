import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string, values?: Record<string, string>) => values?.name ? `${key}:${values.name}`
  : values?.count ? `${key}:${values.count}` : key }) }));
vi.mock("../realtime/gateway", () => ({ onEvent: () => () => undefined }));
const { presenceApi } = vi.hoisted(() => ({ presenceApi: { get: vi.fn() } }));
const { pron } = vi.hoisted(() => ({ pron: { url: vi.fn() } }));
vi.mock("../api/namePronunciation", () => ({ namePronunciationApi: pron }));
vi.mock("../api/presence", () => ({ presenceApi, Availability: { Available: 0, Busy: 1, DoNotDisturb: 2, BeRightBack: 3, Away: 4, Offline: 5 }, WorkLocation: { Office: 1, Remote: 2 } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { PersonCardProvider, PersonName, hoursAhead, workHoursLabel } = await import("./PersonCard");

describe("profile card (T-344)", () => {
  it("opens from a name with availability, notes and email, and chats or calls the person", async () => {
    presenceApi.get.mockResolvedValue([{ userId: "u1", availability: 1, message: "Heads down until 3", showMessageWhenMessaging: false, outOfOffice: true,
      outOfOfficeMessage: "Back Monday", workLocation: 2, outsideWorkHours: true }]);
    const actions = { load: vi.fn().mockResolvedValue({ userId: "u1", displayName: "Lan Pham", email: "lan@acme.test", isGuest: false, department: null, jobTitle: null, managers: [], directReports: [], timeZone: "Asia/Ho_Chi_Minh" }), chat: vi.fn(), call: vi.fn() };
    render(<PersonCardProvider actions={actions}><PersonName userId="u1" name="Lan" /><PersonName name="App" /></PersonCardProvider>);
    expect(screen.queryByRole("button", { name: "person.open:App" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "person.open:Lan" }));
    const card = await screen.findByRole("dialog", { name: "person.card:Lan Pham" });
    expect(actions.load).toHaveBeenCalledWith("u1");
    expect(await screen.findByText("presence.busy")).toBeTruthy();
    expect(screen.getByText("Heads down until 3")).toBeTruthy();
    expect(screen.getByText("presence.outOfOffice: Back Monday")).toBeTruthy();
    // Where they work today (T-476).
    expect(screen.getByText("presence.workRemote")).toBeTruthy();
    // Their local time (T-480).
    expect(await screen.findByText(/person.localTime/)).toBeTruthy();
    expect(screen.getByText("presence.outsideWorkHours")).toBeTruthy();
    expect(screen.getByRole("link", { name: "lan@acme.test" }).getAttribute("href")).toBe("mailto:lan@acme.test");
    fireEvent.click(screen.getByRole("button", { name: /person.videoCall/ }));
    expect(actions.call).toHaveBeenCalledWith("u1", true);
    expect(screen.queryByRole("dialog")).toBeNull();

    fireEvent.click(screen.getByRole("button", { name: "person.open:Lan" }));
    fireEvent.click(await screen.findByRole("button", { name: /person.chat/ }));
    expect(actions.chat).toHaveBeenCalledWith("u1");
    fireEvent.click(screen.getByRole("button", { name: "person.open:Lan" }));
    fireEvent.keyDown(await screen.findByRole("dialog"), { key: "Escape" });
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(card).toBeTruthy();
  });

  it("opens from a person mentioned in a message, not from @everyone", async () => {
    presenceApi.get.mockResolvedValue([]);
    const { SafeHtml } = await import("../modules/chat/SafeHtml");
    const actions = { load: vi.fn().mockResolvedValue({ userId: "11111111-1111-1111-1111-111111111111", displayName: "Lan Pham", email: null, isGuest: false, department: null, jobTitle: null, managers: [], directReports: [] }), chat: vi.fn(), call: vi.fn() };
    render(<PersonCardProvider actions={actions}><SafeHtml className="bc-message-body"
      html='<p>Hi <span data-type="mention" data-id="11111111-1111-1111-1111-111111111111">@Lan</span> and <span data-type="mention" data-id="everyone">@everyone</span></p>' /></PersonCardProvider>);
    expect(screen.getAllByRole("button")).toHaveLength(1);
    fireEvent.keyDown(screen.getByRole("button", { name: "@Lan" }), { key: "Enter" });
    expect(await screen.findByRole("dialog", { name: "person.card:Lan Pham" })).toBeTruthy();
    expect(actions.load).toHaveBeenCalledWith("11111111-1111-1111-1111-111111111111");
  });

  it("shows the job title, department and organisation chart, and opens the card of someone in it", async () => {
    presenceApi.get.mockResolvedValue([]);
    const profiles: Record<string, object> = {
      u1: { userId: "u1", displayName: "Lan Pham", email: null, isGuest: false, department: "Engineering", jobTitle: "Developer",
        managers: [{ userId: "h", displayName: "Hoa", jobTitle: "Head" }, { userId: "c", displayName: "Chi", jobTitle: "CEO" }],
        directReports: [{ userId: "a", displayName: "An", jobTitle: null }] },
      h: { userId: "h", displayName: "Hoa", email: null, isGuest: false, department: null, jobTitle: "Head", managers: [], directReports: [] },
    };
    const actions = { load: vi.fn((id: string) => Promise.resolve(profiles[id])), chat: vi.fn(), call: vi.fn() };
    render(<PersonCardProvider actions={actions as never}><PersonName userId="u1" name="Lan" /></PersonCardProvider>);
    fireEvent.click(screen.getByRole("button", { name: "person.open:Lan" }));
    expect(await screen.findByText("Developer · Engineering")).toBeTruthy();
    const chart = screen.getByRole("region", { name: "person.orgChart" });
    expect([...chart.querySelectorAll("ol > li")].map((item) => item.textContent)).toEqual(["Chi · CEO", "Hoa · Head", "Lan Pham"]);
    expect(screen.getByText("person.directReports:1")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: /^Hoa/ }));
    expect(await screen.findByRole("dialog", { name: "person.card:Hoa" })).toBeTruthy();
    expect(actions.load).toHaveBeenLastCalledWith("h");
  });

  it("is plain text without a provider", () => {
    render(<PersonName userId="u1" name="Lan" />);
    expect(screen.queryByRole("button")).toBeNull();
    expect(screen.getByText("Lan")).toBeTruthy();
  });

  it("counts how far another time zone is from mine, half hours too (T-480)", () => {
    const now = new Date(Date.UTC(2026, 11, 14, 6, 0));
    expect(hoursAhead(Intl.DateTimeFormat().resolvedOptions().timeZone, now)).toBe(0);
    expect(hoursAhead("Asia/Kolkata", now) - hoursAhead("UTC", now)).toBe(5.5);
    expect(hoursAhead("America/New_York", now) - hoursAhead("UTC", now)).toBe(-5);
  });

  it("writes work hours with a run of days as one range (T-484)", () => {
    expect(workHoursLabel({ startMinute: 540, endMinute: 1020, days: 0b0111110, timeZone: "Asia/Bangkok" }, "en-GB"))
      .toBe("Mon–Fri 9:00–17:00 (Asia/Bangkok)");
    expect(workHoursLabel({ startMinute: 480, endMinute: 720, days: 0b1000011, timeZone: "UTC" }, "en-GB"))
      .toBe("Sat–Mon 8:00–12:00 (UTC)");
    expect(workHoursLabel({ startMinute: 480, endMinute: 720, days: 0b0001010, timeZone: "UTC" }, "en-GB"))
      .toBe("Mon, Wed 8:00–12:00 (UTC)");
    // Different hours each day (T-490): Friday is shorter.
    const byDay = [0, 0, 540, 1020, 540, 1020, 540, 1020, 540, 1020, 540, 720, 0, 0];
    expect(workHoursLabel({ startMinute: 540, endMinute: 1020, days: 0b0111110, timeZone: "UTC", byDay }, "en-GB"))
      .toBe("Mon–Thu 9:00–17:00, Fri 9:00–12:00 (UTC)");
    // A second range (T-777): Friday afternoon too.
    const two = [...byDay, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 780, 900, 0, 0];
    expect(workHoursLabel({ startMinute: 540, endMinute: 1020, days: 0b0111110, timeZone: "UTC", byDay: two }, "en-GB"))
      .toBe("Mon–Thu 9:00–17:00, Fri 9:00–12:00, 13:00–15:00 (UTC)");
  });
});

describe("block contact on the profile card (T-743)", () => {
  it("blocks the person in our chat, then offers unblocking", async () => {
    presenceApi.get.mockResolvedValue([]);
    vi.spyOn(window, "confirm").mockReturnValue(true);
    const state = vi.fn().mockResolvedValueOnce("blockable").mockResolvedValue("blocked");
    const set = vi.fn().mockResolvedValue(undefined);
    const actions = { load: vi.fn().mockResolvedValue({ userId: "u1", displayName: "Lan Pham", email: null, isGuest: false, department: null, jobTitle: null,
      managers: [], directReports: [] }), chat: vi.fn(), call: vi.fn(), blocking: { state, set } };
    render(<PersonCardProvider actions={actions}><PersonName userId="u1" name="Lan" /></PersonCardProvider>);
    fireEvent.click(screen.getByRole("button", { name: "person.open:Lan" }));
    fireEvent.click(await screen.findByRole("button", { name: "person.blockContact" }));
    await waitFor(() => expect(set).toHaveBeenCalledWith("u1", true));
    expect(await screen.findByRole("button", { name: "person.unblockContact" })).toBeTruthy();
  });
});

describe("name pronunciation on the profile card (T-751)", () => {
  it("plays their recording from the speaker next to the name, only when they have one", async () => {
    presenceApi.get.mockResolvedValue([]);
    const play = vi.fn().mockResolvedValue(undefined);
    vi.stubGlobal("Audio", class { onended: (() => void) | null = null; onerror: (() => void) | null = null; constructor(public src: string) {} play = play; });
    pron.url.mockResolvedValue("blob:name");
    const base = { email: null, isGuest: false, department: null, jobTitle: null, managers: [], directReports: [] };
    const actions = { load: vi.fn().mockResolvedValueOnce({ ...base, userId: "u1", displayName: "Lan Pham", namePronunciation: true })
      .mockResolvedValueOnce({ ...base, userId: "u2", displayName: "Minh", namePronunciation: false }), chat: vi.fn(), call: vi.fn() };
    render(<PersonCardProvider actions={actions}><PersonName userId="u1" name="Lan" /><PersonName userId="u2" name="Minh" /></PersonCardProvider>);
    fireEvent.click(screen.getByRole("button", { name: "person.open:Lan" }));
    fireEvent.click(await screen.findByRole("button", { name: "person.playName:Lan Pham" }));
    await waitFor(() => expect(play).toHaveBeenCalled());
    expect(pron.url).toHaveBeenCalledWith("u1");
    fireEvent.click(screen.getByRole("button", { name: "person.open:Minh" }));
    await screen.findByRole("dialog", { name: "person.card:Minh" });
    expect(screen.queryByRole("button", { name: /person.playName/ })).toBeNull();
    vi.unstubAllGlobals();
  });
});
