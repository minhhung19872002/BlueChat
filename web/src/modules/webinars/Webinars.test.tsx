import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { ApiError } from "../../api/errors";
import type { Meeting } from "../../api/meetings";
import type { WebinarPage as Page } from "../../api/webinars";
import type { Me } from "../../api/types";
import { useSession } from "../../store/session";

const calls = {
  publish: vi.fn(), insights: vi.fn(() => Promise.resolve({ pageViews: 7, registered: 3, pending: 1, waitlisted: 0, rejected: 0, cancelled: 2, attended: 1 })), presenterPhotoUrl: vi.fn((code: string, id: string) => `/api/v1/events/${code}/presenters/${id}/photo`), externalPresenters: vi.fn(() => Promise.resolve([])), sitePresenters: vi.fn(() => Promise.resolve([])),
  page: vi.fn(), imageUrl: vi.fn((code: string, image: string) => `/api/v1/events/${code}/${image}`), theming: vi.fn(), saveTheming: vi.fn(), register: vi.fn(), cancel: vi.fn(), settings: vi.fn(), registrations: vi.fn(), answer: vi.fn(), publishRecording: vi.fn(), saveSettings: vi.fn(), exportCsv: vi.fn(),
};
vi.mock("../../api/webinars", async (original) => ({
  ...(await original<typeof import("../../api/webinars")>()),
  webinarsApi: new Proxy({}, { get: (_, key: string) => (...args: unknown[]) => (calls as Record<string, (...a: unknown[]) => unknown>)[key]!(...args) }),
}));
const recap = vi.fn();
vi.mock("../../api/meetings", async (original) => {
  const real = await original<typeof import("../../api/meetings")>();
  return { ...real, meetingsApi: { ...real.meetingsApi, recap: (...args: unknown[]) => recap(...args) } };
});
const guestJoin = vi.fn();
vi.mock("../../api/guest", async (original) => ({
  ...(await original<typeof import("../../api/guest")>()),
  guestJoin: (...args: unknown[]) => guestJoin(...args),
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { WebinarPage } = await import("./WebinarPage");
const { RegistrationsDialog } = await import("./RegistrationsDialog");
const { EventThemingDialog } = await import("./EventThemingDialog");

const launch: Page = {
  code: "123456789012", title: "Product launch", descriptionHtml: "<p>What is new</p>", startAt: "2026-12-10T02:00:00Z", endAt: "2026-12-10T03:00:00Z",
  timeZone: "UTC", organizerName: "Lan", public: true, registrationOpen: true, seatsLeft: 3, questions: [{ id: "company", label: "Company", required: true }], cancelled: false,
};

const client = () => new QueryClient({ defaultOptions: { queries: { retry: false } } });
const open = (path: string, signedIn = false, onSignIn = vi.fn()) => render(<QueryClientProvider client={client()}>
  <MemoryRouter initialEntries={[path]}><Routes><Route path="/webinar/:code" element={<WebinarPage signedIn={signedIn} onSignIn={onSignIn} />} /></Routes></MemoryRouter>
</QueryClientProvider>);

describe("registration times (T-650)", () => {
  it("says when registration opens instead of offering the form", async () => {
    calls.page.mockResolvedValue({ ...launch, registrationOpen: false, registrationOpensAt: "2026-12-08T02:00:00Z" });
    open("/webinar/123456789012");
    expect((await screen.findByRole("status")).textContent).toMatch(/^Registration opens .+\.$/);
    expect(screen.queryByRole("button", { name: "Register" })).toBeNull();
  });
});

describe("a webinar's recording for registrants (T-654)", () => {
  it("offers a registrant the recording with their own link once it is published", async () => {
    calls.page.mockResolvedValue({ ...launch, recording: true });
    open("/webinar/123456789012?t=tok-1");
    const link = await screen.findByRole("link", { name: "Watch the recording" });
    expect(link.getAttribute("href")).toBe("/webinar/123456789012/recording?t=tok-1");
  });

  it("shows the registration insights (T-870)", async () => {
    calls.settings.mockResolvedValue({ public: true, capacity: null, requireApproval: false, waitlist: false, questions: [], registrationOpen: true });
    calls.registrations.mockResolvedValue([]);
    render(<QueryClientProvider client={client()}>
      <RegistrationsDialog meeting={{ id: "m1", title: "Launch", joinCode: "123456789012" } as Meeting} onClose={() => undefined} />
    </QueryClientProvider>);
    const insights = await screen.findByLabelText("Insights");
    expect(insights.textContent).toContain("Page views7");
    expect(insights.textContent).toContain("Cancelled2");
  });

  it("charts sign-ups by day and downloads the insights as CSV (T-876)", async () => {
    calls.settings.mockResolvedValue({ public: true, capacity: null, requireApproval: false, waitlist: false, questions: [], registrationOpen: true });
    calls.registrations.mockResolvedValue([]);
    calls.insights.mockResolvedValueOnce({ pageViews: 7, registered: 3, pending: 1, waitlisted: 0, rejected: 0, cancelled: 2, attended: 1,
      daily: [{ date: "2026-12-01", registrations: 2 }, { date: "2026-12-03", registrations: 4 }] } as never);
    const blobs: Blob[] = [];
    const create = vi.fn((b: Blob) => { blobs.push(b); return "blob:x"; });
    Object.assign(URL, { createObjectURL: create, revokeObjectURL: vi.fn() });
    const click = vi.spyOn(HTMLAnchorElement.prototype, "click").mockImplementation(() => undefined);
    render(<QueryClientProvider client={client()}>
      <RegistrationsDialog meeting={{ id: "m1", title: "Launch", joinCode: "123456789012" } as Meeting} onClose={() => undefined} />
    </QueryClientProvider>);
    expect(await screen.findByText("Sign-ups by day")).toBeTruthy();
    expect(screen.getByLabelText("Dec 3: 4")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Download insights" }));
    expect(click).toHaveBeenCalled();
    const text = await blobs[0]!.text();
    expect(text).toContain("Page views,7");
    expect(text).toContain("2026-12-03,4");
    click.mockRestore();
  });

  it("narrows the list by status and approves the chosen people together (T-869)", async () => {
    calls.settings.mockResolvedValue({ public: true, capacity: 10, requireApproval: true, waitlist: true, questions: [], registrationOpen: true });
    const reg = (id: string, status: number) => ({ id, name: id, email: `${id}@ext.test`, status, registeredAt: "2026-12-01T00:00:00Z", answers: {} });
    calls.registrations.mockResolvedValue([reg("Ann", 1), reg("Bo", 1), reg("Cy", 2), reg("Di", 0)]);
    calls.answer.mockResolvedValue({});
    render(<QueryClientProvider client={client()}>
      <RegistrationsDialog meeting={{ id: "m1", title: "Launch", joinCode: "123456789012", startAt: "2026-12-10T02:00:00Z", endAt: "2026-12-10T03:00:00Z" } as Meeting}
        onClose={() => undefined} />
    </QueryClientProvider>);
    fireEvent.change(await screen.findByRole("combobox", { name: "Status" }), { target: { value: "1" } });
    expect(screen.getAllByRole("row")).toHaveLength(3); // the header, Ann, Bo
    fireEvent.click(screen.getByRole("checkbox", { name: "Choose everyone waiting" }));
    fireEvent.click(screen.getByRole("button", { name: "Approve (2)" }));
    await waitFor(() => expect(calls.answer).toHaveBeenCalledTimes(2));
    expect(calls.answer.mock.calls.map((c) => [c[1], c[2]])).toEqual([["Ann", 0], ["Bo", 0]]);
    await waitFor(() => expect(screen.queryByRole("button", { name: /^Approve \(/ })).toBeNull());
  });

  it("lets the organiser publish one of the webinar's ready recordings after confirming", async () => {
    calls.settings.mockResolvedValue({ public: true, capacity: null, requireApproval: false, waitlist: false, questions: [], registrationOpen: true });
    calls.registrations.mockResolvedValue([]);
    recap.mockResolvedValue({ recordings: [
      { id: "rec-1", callId: "c1", status: 2, startedAt: "2026-12-10T02:00:00Z", durationMs: 3_600_000, expiresAt: null },
      { id: "rec-2", callId: "c1", status: 1, startedAt: "2026-12-10T03:00:00Z", durationMs: 0, expiresAt: null },
    ] });
    calls.publishRecording.mockImplementation((_: string, recordingId: string | null) => Promise.resolve({ recordingId }));
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(true);
    render(<QueryClientProvider client={client()}>
      <RegistrationsDialog meeting={{ id: "m1", title: "Launch", joinCode: "123456789012", startAt: "2026-12-10T02:00:00Z", endAt: "2026-12-10T03:00:00Z" } as Meeting}
        onClose={() => undefined} />
    </QueryClientProvider>);
    const select = await screen.findByRole("combobox", { name: "Recording for registrants" }) as HTMLSelectElement;
    expect(select.options).toHaveLength(2); // none, and the one ready
    fireEvent.change(select, { target: { value: "rec-1" } });
    expect(confirm).toHaveBeenCalled();
    await waitFor(() => expect(calls.publishRecording).toHaveBeenCalledWith("m1", "rec-1"));
    confirm.mockRestore();
  });
});

describe("event theming (T-337)", () => {
  it("shows the organiser's banner, logo and colour on the registration page", async () => {
    calls.page.mockResolvedValue({ ...launch, theming: { themeColor: "#1b5e20", banner: true, logo: true } });
    open("/webinar/123456789012");
    const page = await screen.findByRole("main", { name: "Product launch" });
    expect(page.classList.contains("bc-webinar-themed")).toBe(true);
    expect(page.style.getPropertyValue("--bc-event")).toBe("#1b5e20");
    expect(page.querySelector(".bc-webinar-banner")?.getAttribute("src")).toBe("/api/v1/events/123456789012/banner");
    expect(screen.getByRole("img", { name: "Logo of Lan" }).getAttribute("src")).toBe("/api/v1/events/123456789012/logo");
  });

  it("keeps the images it has, sets a colour and removes the logo", async () => {
    calls.theming.mockResolvedValue({ themeColor: null, banner: true, logo: true, bannerFileId: "b1", logoFileId: "l1" });
    calls.saveTheming.mockResolvedValue({});
    const onClose = vi.fn();
    render(<EventThemingDialog meeting={{ id: "m1", conversationId: "c1" } as Meeting} onClose={onClose} />);
    fireEvent.click(await screen.findByRole("checkbox", { name: "Use my own colour" }));
    fireEvent.change(screen.getByLabelText("Theme colour", { selector: "input[type=color]" }), { target: { value: "#0d47a1" } });
    fireEvent.click(screen.getAllByRole("button", { name: "Remove" })[1]!);
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(calls.saveTheming).toHaveBeenCalledWith("m1", { bannerFileId: "b1", logoFileId: null, themeColor: "#0d47a1" }));
    expect(onClose).toHaveBeenCalled();
  });
});

describe("webinar registration page", () => {
  it("registers someone without an account with name, email and the required answer", async () => {
    calls.page.mockResolvedValue(launch);
    calls.register.mockResolvedValue(0);
    sessionStorage.clear();
    open("/webinar/123456789012");
    expect(await screen.findByRole("heading", { name: "Product launch" })).toBeTruthy();
    // The first opening in this browser session is a view (T-870).
    expect(calls.page).toHaveBeenCalledWith("123456789012", true);
    expect(screen.getByText("Seats left: 3")).toBeTruthy();
    expect(screen.getByText("What is new")).toBeTruthy();
    const submit = screen.getByRole("button", { name: "Register" });
    fireEvent.change(screen.getByLabelText("Your name"), { target: { value: " Vy " } });
    fireEvent.change(screen.getByLabelText("Email"), { target: { value: "vy@ext.test" } });
    expect(submit.hasAttribute("disabled")).toBe(true);
    fireEvent.change(screen.getByLabelText("Company (required)"), { target: { value: "Acme" } });
    fireEvent.click(submit);
    expect(await screen.findByText(/You're registered/)).toBeTruthy();
    expect(calls.register).toHaveBeenCalledWith("123456789012", "Vy", "vy@ext.test", { company: "Acme" });
  });

  it("shows the presenters with their bios and photos (T-865, T-868)", async () => {
    calls.page.mockResolvedValue({ ...launch, presenters: [
      { id: "p1", name: "Sam", title: "Head of research", bio: "Sam leads the lab.", photo: true },
      { id: "p2", name: "Pat", title: null, bio: null, photo: false },
    ] });
    open("/webinar/123456789012");
    const section = await screen.findByRole("region", { name: "Presenters" });
    expect(section.textContent).toContain("Head of research");
    expect(section.textContent).toContain("Sam leads the lab.");
    expect(within(section).getByRole("img", { name: "Sam" }).getAttribute("src")).toBe("/api/v1/events/123456789012/presenters/p1/photo");
    expect(within(section).queryByRole("img", { name: "Pat" })).toBeNull();
  });

  it("offers sharing the public event once registered, unless the organiser turned it off (T-867)", async () => {
    calls.page.mockResolvedValue({ ...launch, socialSharing: true });
    calls.register.mockResolvedValue(0);
    open("/webinar/123456789012");
    expect(await screen.findByRole("heading", { name: "Product launch" })).toBeTruthy();
    expect(screen.queryByRole("group", { name: "Share this event" })).toBeNull();
    fireEvent.change(screen.getByLabelText("Your name"), { target: { value: "Vy" } });
    fireEvent.change(screen.getByLabelText("Email"), { target: { value: "vy@ext.test" } });
    fireEvent.change(screen.getByLabelText("Company (required)"), { target: { value: "Acme" } });
    fireEvent.click(screen.getByRole("button", { name: "Register" }));
    const share = await screen.findByRole("group", { name: "Share this event" });
    const href = within(share).getByRole("link", { name: "LinkedIn" }).getAttribute("href")!;
    expect(decodeURIComponent(href)).toContain("/webinar/123456789012");
    expect(within(share).getByRole("link", { name: "Email" }).getAttribute("href")).toMatch(/^mailto:\?subject=Product%20launch/);
    cleanup();
    calls.page.mockResolvedValue({ ...launch, socialSharing: false });
    open("/webinar/123456789012");
    fireEvent.change(await screen.findByLabelText("Your name"), { target: { value: "Vy" } });
    fireEvent.change(screen.getByLabelText("Email"), { target: { value: "vy@ext.test" } });
    fireEvent.change(screen.getByLabelText("Company (required)"), { target: { value: "Acme" } });
    fireEvent.click(screen.getByRole("button", { name: "Register" }));
    expect(await screen.findByText(/You're registered/)).toBeTruthy();
    expect(screen.queryByRole("group", { name: "Share this event" })).toBeNull();
  });

  it("registers a signed-in person as themselves and says when they wait for approval", async () => {
    calls.page.mockResolvedValue({ ...launch, public: false, questions: [] });
    calls.register.mockResolvedValue(1);
    open("/webinar/123456789012", true);
    fireEvent.click(await screen.findByRole("button", { name: "Register" }));
    expect(await screen.findByText(/will review your registration/)).toBeTruthy();
    expect(screen.queryByLabelText("Email")).toBeNull();
    expect(calls.register).toHaveBeenCalledWith("123456789012", null, null, {});
  });

  it("offers signing in when the webinar is not visible, and shows the server's reason when registering fails", async () => {
    calls.page.mockRejectedValueOnce(new ApiError(404, "webinar_not_found", ""));
    const onSignIn = vi.fn();
    open("/webinar/123456789012", false, onSignIn);
    fireEvent.click(await screen.findByRole("button", { name: "Sign in instead" }));
    expect(onSignIn).toHaveBeenCalled();
    cleanup();

    calls.page.mockResolvedValue({ ...launch, questions: [] });
    calls.register.mockRejectedValue(new ApiError(409, "webinar_full", "This webinar is full."));
    open("/webinar/123456789012");
    fireEvent.change(await screen.findByLabelText("Your name"), { target: { value: "Vy" } });
    fireEvent.change(screen.getByLabelText("Email"), { target: { value: "vy@ext.test" } });
    fireEvent.click(screen.getByRole("button", { name: "Register" }));
    expect((await screen.findByRole("alert")).textContent).toBe("This webinar is full.");
  });

  it("joins from one's own link without a name or passcode, or cancels the registration", async () => {
    calls.page.mockResolvedValue(launch);
    guestJoin.mockResolvedValue({ pass: "p", state: 0, title: "Product launch", ticket: null });
    vi.stubGlobal("MediaStream", class { getTracks() { return []; } getAudioTracks() { return []; } getVideoTracks() { return []; } });
    open("/webinar/123456789012?t=secret");
    fireEvent.click(await screen.findByRole("button", { name: "Join the webinar" }));
    // The devices first, as anyone joining (BUG-335); none here, so to listen.
    expect(await screen.findByText(/No microphone was found/)).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Join now" }));
    expect(await screen.findByText(/has not started yet/)).toBeTruthy();
    expect(guestJoin).toHaveBeenCalledWith("123456789012", "", "", "secret", false);
    cleanup();
    vi.unstubAllGlobals();

    calls.cancel.mockResolvedValue(true);
    vi.spyOn(window, "confirm").mockReturnValue(true);
    open("/webinar/123456789012?t=secret");
    fireEvent.click(await screen.findByRole("button", { name: "Cancel my registration" }));
    expect(await screen.findByText("Your registration is cancelled.")).toBeTruthy();
    expect(calls.cancel).toHaveBeenCalledWith("123456789012", "secret");
  });
});

describe("webinar registrations, the organiser's", () => {
  it("lists registrations with answers, approves one waiting and closes registration", async () => {
    calls.settings.mockResolvedValue({ public: true, capacity: 2, requireApproval: true, waitlist: false, questions: [{ id: "company", label: "Company", required: false }], registrationOpen: true });
    calls.registrations.mockResolvedValue([
      { id: "r1", name: "Ann", email: "ann@ext.test", status: 0, registeredAt: "2026-12-06T02:00:00Z", answers: { company: "Acme" }, attendedSeconds: 600 },
      { id: "r2", name: "Bob", email: "bob@ext.test", status: 1, registeredAt: "2026-12-06T03:00:00Z", answers: {}, attendedSeconds: null },
    ]);
    calls.answer.mockResolvedValue({});
    calls.saveSettings.mockImplementation((_: string, s: object) => Promise.resolve(s));
    render(<QueryClientProvider client={client()}>
      <RegistrationsDialog meeting={{ id: "m1", title: "Launch", joinCode: "123456789012" } as Meeting} onClose={() => undefined} />
    </QueryClientProvider>);
    expect(await screen.findByText("Acme")).toBeTruthy();
    expect(within(screen.getByRole("table")).getByText("Awaiting approval")).toBeTruthy();
    expect(screen.getByText("Did not attend")).toBeTruthy();
    expect(screen.getByText(/1 of 2 seats taken/)).toBeTruthy();
    expect((screen.getByLabelText("Registration page") as HTMLInputElement).value).toMatch(/\/webinar\/123456789012$/);
    fireEvent.click(screen.getByRole("button", { name: "Approve Bob" }));
    await waitFor(() => expect(calls.answer).toHaveBeenCalledWith("m1", "r2", 0));
    fireEvent.click(screen.getByRole("button", { name: "Close registration" }));
    expect(await screen.findByRole("button", { name: "Reopen registration" })).toBeTruthy();
    expect(calls.saveSettings).toHaveBeenCalledWith("m1", expect.objectContaining({ registrationOpen: false }));
  });

  it("sets a time registration closes and takes it away again (T-649)", async () => {
    calls.settings.mockResolvedValue({ public: true, capacity: null, requireApproval: false, waitlist: false, questions: [], registrationOpen: true });
    calls.registrations.mockResolvedValue([]);
    calls.saveSettings.mockReset();
    calls.saveSettings.mockImplementation((_: string, s: object) => Promise.resolve(s));
    render(<QueryClientProvider client={client()}>
      <RegistrationsDialog meeting={{ id: "m1", title: "Launch", joinCode: "123456789012", startAt: "2027-01-10T09:00:00Z", endAt: "2027-01-10T10:00:00Z" } as Meeting}
        onClose={() => undefined} />
    </QueryClientProvider>);
    fireEvent.click(await screen.findByRole("checkbox", { name: "Open registration at a set time" }));
    fireEvent.change(screen.getByLabelText("Registration opens at"), { target: { value: "2027-01-05T08:00" } });
    fireEvent.click(screen.getByRole("button", { name: "Save opening time" }));
    await waitFor(() => expect(calls.saveSettings).toHaveBeenCalledWith("m1", expect.objectContaining({ registrationStartsAt: new Date("2027-01-05T08:00").toISOString() })));
    fireEvent.click(screen.getByRole("checkbox", { name: "Close registration at a set time" }));
    fireEvent.change(screen.getByLabelText("Registration closes at"), { target: { value: "2027-01-09T18:30" } });
    fireEvent.click(screen.getByRole("button", { name: "Save closing time" }));
    await waitFor(() => expect(calls.saveSettings).toHaveBeenCalledWith("m1", expect.objectContaining({ registrationEndsAt: new Date("2027-01-09T18:30").toISOString() })));
    expect(await screen.findByText(/closes/)).toBeTruthy();
    fireEvent.click(screen.getByRole("checkbox", { name: "Close registration at a set time" }));
    await waitFor(() => expect(calls.saveSettings).toHaveBeenLastCalledWith("m1", expect.objectContaining({ registrationEndsAt: null })));
    // The first reminder (T-653): a day before unless chosen.
    const reminder = screen.getByRole("combobox", { name: "Send the reminder email" }) as HTMLSelectElement;
    expect(reminder.selectedOptions[0]?.textContent).toBe("1 day before");
    fireEvent.change(reminder, { target: { value: "2" } });
    await waitFor(() => expect(calls.saveSettings).toHaveBeenLastCalledWith("m1", expect.objectContaining({ reminderHours: 2 })));
  });

  it("turns attendee emails off for a private webinar nobody registered for yet, and keeps them for a public one (T-659)", async () => {
    calls.settings.mockResolvedValue({ public: false, capacity: null, requireApproval: false, waitlist: false, questions: [], registrationOpen: true });
    calls.registrations.mockResolvedValue([]);
    calls.saveSettings.mockReset();
    calls.saveSettings.mockImplementation((_: string, s: object) => Promise.resolve(s));
    const meeting = { id: "m1", title: "Launch", joinCode: "123456789012", startAt: "2027-01-10T09:00:00Z", endAt: "2027-01-10T10:00:00Z" } as Meeting;
    const { unmount } = render(<QueryClientProvider client={client()}><RegistrationsDialog meeting={meeting} onClose={() => undefined} /></QueryClientProvider>);
    const mails = await screen.findByRole("checkbox", { name: "Send emails to attendees" }) as HTMLInputElement;
    await waitFor(() => expect(mails.disabled).toBe(false));
    expect(mails.checked).toBe(true);
    fireEvent.click(mails);
    await waitFor(() => expect(calls.saveSettings).toHaveBeenLastCalledWith("m1", expect.objectContaining({ attendeeMails: false })));
    unmount();
    calls.settings.mockResolvedValue({ public: true, capacity: null, requireApproval: false, waitlist: false, questions: [], registrationOpen: true });
    render(<QueryClientProvider client={client()}><RegistrationsDialog meeting={meeting} onClose={() => undefined} /></QueryClientProvider>);
    expect(((await screen.findByRole("checkbox", { name: "Send emails to attendees" })) as HTMLInputElement).disabled).toBe(true);
    expect(screen.getByText(/A public webinar always emails its attendees/)).toBeTruthy();
  });
});

const createTownHall = vi.fn();
vi.mock("../../api/townhalls", () => ({ townHallsApi: { create: (...args: unknown[]) => createTownHall(...args), start: vi.fn() } }));
const { NewTownHallDialog } = await import("./NewTownHallDialog");

describe("a new town hall", () => {
  it("schedules it for the organisation or everyone and shows the link to share", async () => {
    createTownHall.mockResolvedValue({ id: "m9", title: "All hands", joinCode: "555566667777" });
    const onCreated = vi.fn();
    render(<QueryClientProvider client={client()}><NewTownHallDialog day={new Date("2026-12-10T00:00:00Z")} timeZone="UTC" onClose={() => undefined} onCreated={onCreated} /></QueryClientProvider>);
    fireEvent.change(screen.getByLabelText("Title"), { target: { value: " All hands " } });
    fireEvent.click(screen.getByLabelText("Also people without an account"));
    fireEvent.click(screen.getByRole("button", { name: "Schedule" }));
    expect((await screen.findByLabelText("Link to the town hall") as HTMLInputElement).value).toMatch(/\/meet\/555566667777$/);
    expect(createTownHall).toHaveBeenCalledWith(expect.objectContaining({ title: "All hands", public: true, presenterIds: [], startAt: "2026-12-10T10:00:00.000Z" }));
    expect(onCreated).toHaveBeenCalled();
  });

  it("offers no public choice when the events policy keeps town halls to the organisation (BUG-145)", async () => {
    useSession.setState({ me: { userId: "me", publicTownHalls: false } as Me });
    try {
      createTownHall.mockResolvedValue({ id: "m8", title: "Inside", joinCode: "555566668888" });
      render(<QueryClientProvider client={client()}><NewTownHallDialog day={new Date("2026-12-10T00:00:00Z")} timeZone="UTC" onClose={() => undefined} onCreated={() => undefined} /></QueryClientProvider>);
      expect(screen.queryByLabelText("Also people without an account")).toBeNull();
      fireEvent.change(screen.getByLabelText("Title"), { target: { value: "Inside" } });
      fireEvent.click(screen.getByRole("button", { name: "Schedule" }));
      await waitFor(() => expect(createTownHall).toHaveBeenLastCalledWith(expect.objectContaining({ title: "Inside", public: false })));
    } finally {
      useSession.setState({ me: null });
    }
  });
});

describe("a webinar saved as a draft (T-860)", () => {
  it("shows the organiser the draft page without the registration form", async () => {
    calls.page.mockResolvedValue({ ...launch, draft: true });
    open("/webinar/123456789012", true);
    expect((await screen.findByText(/^Draft: this is how potential attendees will see the page/))).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Register" })).toBeNull();
  });

  it("offers View draft and Publish site to the organiser until it is published, after asking", async () => {
    calls.settings.mockResolvedValue({ public: true, capacity: null, requireApproval: false, waitlist: false, questions: [], registrationOpen: true, publishedAt: null });
    calls.registrations.mockResolvedValue([]);
    calls.publish.mockResolvedValue({ public: true, capacity: null, requireApproval: false, waitlist: false, questions: [], registrationOpen: true,
      publishedAt: "2026-12-21T02:00:00Z" });
    const confirm = vi.spyOn(window, "confirm").mockReturnValueOnce(false).mockReturnValueOnce(true);
    render(<QueryClientProvider client={client()}>
      <RegistrationsDialog meeting={{ id: "m1", title: "Launch", joinCode: "123456789012" } as Meeting} onClose={() => undefined} />
    </QueryClientProvider>);
    expect((await screen.findByRole("link", { name: "View draft" })).getAttribute("href")).toMatch(/\/webinar\/123456789012$/);
    fireEvent.click(screen.getByRole("button", { name: "Publish site" }));
    expect(calls.publish).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Publish site" }));
    await waitFor(() => expect(calls.publish).toHaveBeenCalledWith("m1"));
    await waitFor(() => expect(screen.queryByRole("button", { name: "Publish site" })).toBeNull());
    expect(confirm).toHaveBeenCalledTimes(2);
    confirm.mockRestore();
  });
});

