import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const byCode = vi.fn();
const join = vi.fn();
vi.mock("../../api/meetings", async (original) => ({
  ...(await original<typeof import("../../api/meetings")>()),
  meetingsApi: { byCode: (c: string) => byCode(c), join: (...args: unknown[]) => join(...args) },
}));
const prepare = vi.fn((_chat: string, _title: string) => undefined);
vi.mock("../../media/CallProvider", () => ({ useCalls: () => ({ prepare, inCall: false }) }));
afterEach(() => { cleanup(); vi.clearAllMocks(); sessionStorage.clear(); forgetMeetingSecret("123456789012"); });

const { default: MeetPage } = await import("./MeetPage");
const { forgetMeetingSecret } = await import("./meetingSecret");
const { ApiError } = await import("../../api/errors");

const secret = "Ab3".repeat(10);
let address = "";
function Address() { const { pathname, hash } = useLocation(); address = pathname + hash; return null; }
const show = (at: string | { pathname: string; state: unknown } = "/meet/123456789012") => render(
  <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
    <MemoryRouter initialEntries={[at]}><Address /><Routes><Route path="/meet/:code" element={<MeetPage />} /></Routes></MemoryRouter>
  </QueryClientProvider>);

describe("joining a meeting by its link", () => {
  it("asks someone not invited for the passcode, then opens the screen before joining the meeting's call", async () => {
    byCode.mockResolvedValue({ id: "m1", title: "All hands", startAt: "2026-12-10T07:30:00Z", endAt: "2026-12-10T08:00:00Z", timeZone: "UTC",
      organizerName: "Boss", cancelled: false, needsPasscode: true, conversationId: null });
    join.mockResolvedValue({ id: "m1", title: "All hands", conversationId: "chat-m1" });
    show();
    expect(await screen.findByRole("heading", { name: "All hands" })).toBeTruthy();
    const button = screen.getByRole("button", { name: "Join" }) as HTMLButtonElement;
    expect(button.disabled).toBe(true);
    fireEvent.change(screen.getByLabelText("Passcode"), { target: { value: " Ab3dEf " } });
    fireEvent.click(button);
    await waitFor(() => expect(prepare).toHaveBeenCalledWith("chat-m1", "All hands"));
    expect(join).toHaveBeenCalledWith("123456789012", "Ab3dEf");
  });

  it("has the passcode already when it was given with the ID (T-999)", async () => {
    byCode.mockResolvedValue({ id: "m1", title: "All hands", startAt: "2026-12-10T07:30:00Z", endAt: "2026-12-10T08:00:00Z", timeZone: "UTC",
      organizerName: "Boss", cancelled: false, needsPasscode: true, conversationId: null });
    join.mockResolvedValue({ id: "m1", title: "All hands", conversationId: "chat-m1" });
    show({ pathname: "/meet/123456789012", state: { passcode: "Ab3dEf" } });
    fireEvent.click(await screen.findByRole("button", { name: "Join" }));
    await waitFor(() => expect(join).toHaveBeenCalledWith("123456789012", "Ab3dEf"));
  });

  it("joins from a shared link without asking for the passcode, and takes its secret out of the address (T-1000)", async () => {
    byCode.mockResolvedValue({ id: "m1", title: "All hands", startAt: "2026-12-10T07:30:00Z", endAt: "2026-12-10T08:00:00Z", timeZone: "UTC",
      organizerName: "Boss", cancelled: false, needsPasscode: true, conversationId: null });
    join.mockResolvedValue({ id: "m1", title: "All hands", conversationId: "chat-m1" });
    show(`/meet/123456789012#k=${secret}`);
    const button = await screen.findByRole("button", { name: "Join" }) as HTMLButtonElement;
    expect(address).toBe("/meet/123456789012");
    expect(byCode).toHaveBeenCalledWith("123456789012");
    expect(screen.queryByLabelText("Passcode")).toBeNull();
    fireEvent.click(button);
    await waitFor(() => expect(prepare).toHaveBeenCalledWith("chat-m1", "All hands"));
    expect(join).toHaveBeenCalledWith("123456789012", null, secret);
    expect(JSON.stringify({ ...sessionStorage })).not.toContain(secret);
  });

  it("asks for the passcode when the link was renewed since (T-1000)", async () => {
    byCode.mockResolvedValue({ id: "m1", title: "All hands", startAt: "2026-12-10T07:30:00Z", endAt: "2026-12-10T08:00:00Z", timeZone: "UTC",
      organizerName: "Boss", cancelled: false, needsPasscode: true, conversationId: null });
    join.mockRejectedValue(new ApiError(403, "meeting_passcode_wrong", "The passcode is not right."));
    show(`/meet/123456789012#k=${secret}`);
    fireEvent.click(await screen.findByRole("button", { name: "Join" }));
    expect((await screen.findByRole("alert")).textContent).toContain("This link no longer works");
    expect(screen.getByLabelText("Passcode")).toBeTruthy();
  });

  it("shows how many are in and whether the organiser is, only when the meeting says so (T-604)", async () => {
    const lobby = { id: "m1", title: "All hands", startAt: "2026-12-10T07:30:00Z", endAt: "2026-12-10T08:00:00Z", timeZone: "UTC",
      organizerName: "Boss", cancelled: false, needsPasscode: false, conversationId: "chat-m1" };
    byCode.mockResolvedValue({ ...lobby, peopleIn: 3, organizerIn: false });
    show();
    expect((await screen.findByRole("status")).textContent).toBe("In the meeting: 3 · The organiser hasn't joined yet");
    cleanup();
    byCode.mockResolvedValue({ ...lobby, peopleIn: null, organizerIn: null });
    show();
    expect(await screen.findByRole("heading", { name: "All hands" })).toBeTruthy();
    expect(screen.queryByRole("status")).toBeNull();
  });

  it("does not offer to join once the link has expired (T-897)", async () => {
    byCode.mockResolvedValue({ id: "m1", title: "All hands", startAt: "2026-09-10T07:30:00Z", endAt: "2026-09-10T08:00:00Z", timeZone: "UTC",
      organizerName: "Boss", cancelled: false, expired: true, needsPasscode: true, conversationId: null });
    show();
    expect((await screen.findByRole("alert")).textContent).toContain("link has expired");
    expect(screen.queryByRole("button", { name: "Join" })).toBeNull();
  });

  it("says so when no meeting has the code", async () => {
    byCode.mockRejectedValue(new Error("meeting_not_found"));
    show();
    expect(await screen.findByText("No meeting has this code.")).toBeTruthy();
  });
});
