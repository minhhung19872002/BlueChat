import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { ApiError } from "../../api/errors";
import type { Meeting } from "../../api/meetings";

const rooms = vi.fn();
const attendance = vi.fn();
const attendanceCsv = vi.fn();
vi.mock("../../api/meetings", async (original) => ({
  ...(await original<typeof import("../../api/meetings")>()),
  meetingsApi: { rooms: (id: string) => rooms(id), attendance: (id: string) => attendance(id), attendanceCsv: (id: string) => attendanceCsv(id) },
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); vi.unstubAllGlobals(); });

const { AttendanceDialog } = await import("./AttendanceDialog");

const meeting = { id: "m1", title: "Weekly", organizerId: "me" } as Meeting;

function show() {
  return render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
    <AttendanceDialog meeting={meeting} onClose={() => undefined} />
  </QueryClientProvider>);
}

describe("attendance report", () => {
  it("shows only who came when the organiser's events policy says identities only (T-667)", async () => {
    rooms.mockResolvedValue([{ callId: "c1", startedAt: "2026-12-01T02:00:00Z", endedAt: "2026-12-01T03:00:00Z", people: 1 }]);
    attendance.mockResolvedValue({ callId: "c1", meetingId: "m1", title: "Talk", startedAt: "", endedAt: null, identityOnly: true,
      people: [{ userId: "u1", displayName: "Lan", email: "lan@acme.test", role: null, firstJoin: null, lastLeave: null, seconds: 0, stretches: [] }] });
    show();
    expect(await screen.findByText("lan@acme.test")).toBeTruthy();
    expect(screen.getByText("Your organisation shows only who came to its events.")).toBeTruthy();
    expect(screen.getAllByRole("columnheader").map((h) => h.textContent)).toEqual(["Name", "Email"]);
    expect(screen.queryByText("still in")).toBeNull();
  });

  it("shows someone who asked not to be identified without a name (T-705)", async () => {
    rooms.mockResolvedValue([{ callId: "c1", startedAt: "2026-12-01T02:00:00Z", endedAt: "2026-12-01T03:00:00Z", people: 1 }]);
    attendance.mockResolvedValue({ callId: "c1", meetingId: "m1", title: "Weekly", startedAt: "", endedAt: null,
      people: [{ userId: "x1", displayName: "", email: null, role: 2, firstJoin: "2026-12-01T02:00:00Z", lastLeave: "2026-12-01T02:10:00Z", seconds: 600, stretches: [], hidden: true }] });
    show();
    expect(await screen.findByRole("rowheader", { name: "Identity hidden" })).toBeTruthy();
    expect(screen.getByRole("row", { name: /Identity hidden/ }).textContent).toContain("10:00");
  });

  it("shows each person's answer to recording consent (T-769)", async () => {
    rooms.mockResolvedValue([{ callId: "c1", startedAt: "2026-12-01T02:00:00Z", endedAt: "2026-12-01T03:00:00Z", people: 2 }]);
    attendance.mockResolvedValue({ callId: "c1", meetingId: "m1", title: "Weekly", startedAt: "", endedAt: null, people: [
      { userId: "u1", displayName: "Lan", email: null, role: 2, firstJoin: "2026-12-01T02:00:00Z", lastLeave: null, seconds: 60, stretches: [], recordingConsent: false },
      { userId: "u2", displayName: "Minh", email: null, role: 2, firstJoin: "2026-12-01T02:00:00Z", lastLeave: null, seconds: 60, stretches: [] }] });
    show();
    expect(await screen.findByRole("columnheader", { name: "Recording consent" })).toBeTruthy();
    expect(screen.getByRole("row", { name: /Lan/ }).textContent).toContain("No");
  });

  it("shows who came to the chosen time the meeting met and downloads the CSV", async () => {
    rooms.mockResolvedValue([
      { callId: "c2", startedAt: "2026-12-08T02:00:00Z", endedAt: "2026-12-08T03:00:00Z", people: 2 },
      { callId: "c1", startedAt: "2026-12-01T02:00:00Z", endedAt: "2026-12-01T03:00:00Z", people: 1 },
    ]);
    attendance.mockImplementation((id: string) => Promise.resolve({
      callId: id, meetingId: "m1", title: "Weekly", startedAt: "", endedAt: null,
      people: id === "c2"
        ? [{ userId: "u1", displayName: "Lan", email: null, role: 0, firstJoin: "2026-12-08T02:00:00Z", lastLeave: "2026-12-08T02:45:00Z", seconds: 2700, stretches: [] },
          { userId: "u2", displayName: "Minh", email: null, role: 2, firstJoin: "2026-12-08T02:05:00Z", lastLeave: null, seconds: 65, stretches: [],
            rooms: [{ room: "Budget", joinedAt: "2026-12-08T02:10:00Z", leftAt: "2026-12-08T02:30:00Z" }] }]
        : [{ userId: "u3", displayName: "Thu", email: null, role: 2, firstJoin: "2026-12-01T02:00:00Z", lastLeave: "2026-12-01T02:10:00Z", seconds: 600, stretches: [] }],
    }));
    const createObjectURL = vi.fn(() => "blob:x");
    vi.stubGlobal("URL", Object.assign(URL, { createObjectURL, revokeObjectURL: vi.fn() }));
    attendanceCsv.mockResolvedValue({ blob: new Blob(["x"]), name: "attendance-2026-12-08-0200.csv" });
    show();

    expect(await screen.findByRole("rowheader", { name: "Lan" })).toBeTruthy();
    expect(screen.getByRole("row", { name: /Minh/ }).textContent).toContain("still in");
    expect(screen.getByRole("row", { name: /Lan/ }).textContent).toContain("45:00");
    // T-716: which breakout room, from when until when.
    expect(screen.getByRole("columnheader", { name: "Breakout rooms" })).toBeTruthy();
    expect(screen.getByRole("row", { name: /Minh/ }).textContent).toMatch(/Budget: .+–.+/);
    fireEvent.change(screen.getByLabelText("When"), { target: { value: "c1" } });
    expect(await screen.findByRole("rowheader", { name: "Thu" })).toBeTruthy();
    expect(screen.queryByRole("columnheader", { name: "Breakout rooms" })).toBeNull(); // nobody went into one that time

    fireEvent.click(screen.getByRole("button", { name: "Download CSV" }));
    await waitFor(() => expect(attendanceCsv).toHaveBeenCalledWith("c1"));
    await waitFor(() => expect(createObjectURL).toHaveBeenCalled());
  });

  it("says so when nobody has joined yet", async () => {
    rooms.mockResolvedValue([]);
    show();
    expect(await screen.findByText("Nobody has joined this meeting yet.")).toBeTruthy();
  });

  it("says why when the meeting's options turn the report off (T-369)", async () => {
    rooms.mockRejectedValue(new ApiError(403, "attendance_report_off", "Attendance reports are turned off in this meeting's options."));
    show();
    expect(await screen.findByText("Attendance reports are turned off in this meeting's options.")).toBeTruthy();
    expect(attendance).not.toHaveBeenCalled();
  });
});
