import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const reports = { calls: vi.fn(), call: vi.fn(), callQualityOfCall: vi.fn(), callsCsvUrl: vi.fn((filter: Record<string, string>) => `/csv?${new URLSearchParams(filter)}`) };
vi.mock("../../api/reports", () => ({ reportsApi: reports }));
vi.mock("../../api/client", async (original) => ({ ...(await original<object>()), api: { people: () => Promise.resolve([{ userId: "u-bob", displayName: "Bob", email: null }]) } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { CallMonitorAdmin } = await import("./CallMonitorAdmin");
const show = () => render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><CallMonitorAdmin /></QueryClientProvider>);
const meeting = { callId: "c1", meeting: true, meetingId: "123456789012", video: true, startedAt: "2026-12-30T08:00:00Z", endedAt: null, people: 3, audioPoorMinutes: 2, videoPoorMinutes: 1 };

describe("meetings and calls of the organisation (T-1039)", () => {
  it("shows what goes on now, who is in it, what went wrong for whom and what to try", async () => {
    reports.calls.mockResolvedValue({ calls: [meeting], next: null, shares: [] });
    reports.call.mockResolvedValue({ call: meeting, people: [
      { userId: "u-bob", displayName: "Bob", guest: false, stretches: [{ joinedAt: "2026-12-30T08:00:00Z", leftAt: null }], minutes: 5, audioPoorMinutes: 2, videoPoorMinutes: 0, causes: { loss: 2 } },
      { userId: "g", displayName: "Vy", guest: true, stretches: [{ joinedAt: "2026-12-30T08:00:00Z", leftAt: "2026-12-30T08:01:00Z" }], minutes: 0, audioPoorMinutes: 0, videoPoorMinutes: 0, causes: {} }] });
    reports.callQualityOfCall.mockResolvedValue([]);
    show();
    expect(await screen.findByText("123 456 789 012")).toBeTruthy();
    expect(reports.calls).toHaveBeenCalledWith(true, {}, undefined);
    expect(screen.queryByRole("link", { name: "Download CSV" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: /^Details of the meeting at/ }));
    const people = await screen.findByRole("table", { name: "Who was in it" });
    expect(people.textContent).toContain("still in");
    expect(people.textContent).toContain("Lost sound: 2 min");
    expect(people.textContent).toContain("Vy (Guest)");
    expect(people.textContent).toContain("No measurements");
    expect(screen.getAllByRole("listitem").map((x) => x.textContent)).toEqual([expect.stringMatching(/^Lost sound: usually weak Wi-Fi/)]);
  });

  it("finds a person's completed calls, by trouble, meeting ID and day, page by page, and downloads them", async () => {
    reports.calls.mockImplementation((now: boolean, _filter: object, before?: string) => Promise.resolve(now ? { calls: [], next: null, shares: [] }
      : before ? { calls: [{ ...meeting, callId: "c2", meeting: false, meetingId: null }], next: null, shares: [] }
        : { calls: [{ ...meeting, endedAt: "2026-12-30T09:00:00Z" }], next: "2026-12-30T08:00:00Z", shares: [{ days: 7, calls: 4, withIssues: 1 }] }));
    show();
    expect(await screen.findByText("No meeting or call is going on.")).toBeTruthy();
    fireEvent.change(screen.getByLabelText("Show"), { target: { value: "done" } });
    expect(await screen.findByText("Last 7 days: 4 meetings and calls, 1 with trouble (25%).")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Show more" }));
    expect(await screen.findByRole("button", { name: /^Details of the call at/ })).toBeTruthy();
    expect(reports.calls.mock.calls.at(-1)![2]).toBe("2026-12-30T08:00:00Z");

    fireEvent.change(screen.getByLabelText("Someone who was in it"), { target: { value: "bo" } });
    fireEvent.click(await screen.findByRole("button", { name: "Bob" }));
    fireEvent.change(screen.getByLabelText("Trouble with"), { target: { value: "audio" } });
    fireEvent.change(screen.getByLabelText("Meeting ID"), { target: { value: "123 456" } });
    expect(reports.calls.mock.calls.at(-1)![1]).toEqual({ userId: "u-bob", issue: "audio" });
    fireEvent.change(screen.getByLabelText("Meeting ID"), { target: { value: "123 456 789 012" } });
    fireEvent.change(screen.getByLabelText("Day"), { target: { value: "2026-12-30" } });
    const filter = reports.calls.mock.calls.at(-1)![1] as { from: string; to: string };
    expect(filter).toMatchObject({ userId: "u-bob", issue: "audio", meetingId: "123456789012" });
    expect(Date.parse(filter.to) - Date.parse(filter.from)).toBe(86_400_000);
    expect((await screen.findByRole("link", { name: "Download CSV" })).getAttribute("href")).toContain("userId=u-bob");
    fireEvent.click(screen.getByRole("button", { name: "Stop looking for Bob" }));
    expect(reports.calls.mock.calls.at(-1)![1]).not.toHaveProperty("userId");
  });

  it("says so when the list cannot be read", async () => {
    reports.calls.mockRejectedValue(new Error("no"));
    show();
    expect(await screen.findByRole("alert")).toBeTruthy();
  });
});
