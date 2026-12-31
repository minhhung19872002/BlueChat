import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import type { Meeting } from "../../api/meetings";

const recap = vi.fn();
const deleteRecap = vi.fn();
const shareRecap = vi.fn();
const accessRequests = vi.fn((_id: string): Promise<unknown> => Promise.reject(new Error("organisers only")));
const answerAccess = vi.fn((_id: string, _u: string, _a: boolean) => Promise.resolve(true));
const shares = vi.fn((_id: string): Promise<unknown> => Promise.reject(new Error("organisers only")));
const stopSharing = vi.fn((_id: string, _u: string | null) => Promise.resolve([] as unknown[]));
vi.mock("../../api/meetings", async (original) => ({
  ...(await original<typeof import("../../api/meetings")>()),
  meetingsApi: { recap: (id: string, rooms?: number) => rooms === undefined ? recap(id) : recap(id, rooms), deleteRecap: (id: string) => deleteRecap(id), shareRecap: (id: string, ids: string[]) => shareRecap(id, ids),
    recapShares: (id: string) => shares(id), stopSharingRecap: (id: string, u: string | null) => stopSharing(id, u),
    recapAccessRequests: (id: string) => accessRequests(id), answerRecapAccess: (id: string, u: string, a: boolean) => answerAccess(id, u, a) },
}));
const chatFiles = vi.fn((_id: string, _images: boolean) => Promise.resolve([] as unknown[]));
const people = vi.fn((_q: string) => Promise.resolve([{ userId: "u-cat", displayName: "Cat Tran", email: "cat@x.test" }]));
vi.mock("../../api/client", () => ({ api: { chatFiles: (id: string, images: boolean) => chatFiles(id, images), people: (q: string) => people(q) } }));
const publishRecording = vi.fn((_id: string, _recording: string | null) => Promise.resolve({}));
vi.mock("../../api/townhalls", () => ({ townHallsApi: { publishRecording: (id: string, recording: string | null) => publishRecording(id, recording) } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { RecapDialog } = await import("./RecapDialog");

const show = (onAttendance = vi.fn()) => render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
  <MemoryRouter><RecapDialog meeting={{ id: "m1", title: "Weekly", conversationId: "chat-m1" } as Meeting} onAttendance={onAttendance} onClose={() => undefined} /></MemoryRouter>
</QueryClientProvider>);

describe("meeting recap", () => {
  it("brings the times it met, the chat, the notes, the Q&A and the polls together, with attendance for the organiser", async () => {
    recap.mockResolvedValue({
      meetingId: "m1", title: "Weekly", conversationId: "chat-m1", chatMessages: 12, questions: 3, answeredQuestions: 2, canSeeAttendance: true,
      rooms: [{ callId: "c1", startedAt: "2026-12-07T02:00:00Z", endedAt: "2026-12-07T03:00:00Z", people: 5 }],
      notes: { html: "<p>Decisions: ship it</p>", text: "Decisions: ship it", version: 3 },
      polls: [{ id: "p1", messageId: "x", question: "Lunch?", closed: true }],
    });
    const onAttendance = vi.fn();
    show(onAttendance);
    expect(await screen.findByText("Decisions: ship it")).toBeTruthy();
    expect(screen.getByText(/5 people/)).toBeTruthy();
    expect(screen.getByText(/12 messages/)).toBeTruthy();
    expect(screen.getByText("3 questions, 2 answered")).toBeTruthy();
    expect(screen.getByText(/Lunch\?/)).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Attendance" }));
    expect(onAttendance).toHaveBeenCalled();
  });

  it("narrows the sessions and recordings to one occurrence of a recurring meeting (T-877)", async () => {
    recap.mockResolvedValue({ meetingId: "m1", title: "Weekly", conversationId: "chat-m1", chatMessages: 4, questions: 0, answeredQuestions: 0,
      canSeeAttendance: false, polls: [], notes: null,
      rooms: [{ callId: "c2", startedAt: "2026-12-14T02:00:00Z", endedAt: "2026-12-14T03:00:00Z", people: 3 },
        { callId: "c1", startedAt: "2026-12-07T02:00:00Z", endedAt: "2026-12-07T03:00:00Z", people: 5 }],
      recordings: [{ id: "r1", callId: "c1", status: 2, startedAt: "2026-12-07T02:05:00Z", durationMs: 60000, expiresAt: null }] });
    show();
    const picker = await screen.findByLabelText("Occurrence") as HTMLSelectElement;
    expect(screen.getByText(/5 people/)).toBeTruthy();
    expect(screen.getByText(/3 people/)).toBeTruthy();
    expect(screen.getByRole("option", { name: "All (2)" })).toBeTruthy();
    fireEvent.change(picker, { target: { value: "c2" } });
    expect(screen.queryByText(/5 people/)).toBeNull();
    expect(screen.getByText("No recording from this occurrence.")).toBeTruthy();
    fireEvent.change(picker, { target: { value: "c1" } });
    expect(screen.getByText(/5 people/)).toBeTruthy();
    expect(screen.getByRole("button", { name: "Watch the recording" })).toBeTruthy();
    expect(screen.getByText(/4 messages/)).toBeTruthy();
  });

  it("loads more of the times it met when not all are listed (T-880)", async () => {
    const base = { meetingId: "m1", title: "Weekly", conversationId: "chat-m1", chatMessages: 0, questions: 0, answeredQuestions: 0,
      canSeeAttendance: false, polls: [], notes: null };
    const room = (n: number) => ({ callId: `c${n}`, startedAt: `2026-12-${String(n).padStart(2, "0")}T02:00:00Z`, endedAt: null, people: n });
    recap.mockResolvedValueOnce({ ...base, rooms: [room(3), room(2)], moreRooms: true })
      .mockResolvedValueOnce({ ...base, rooms: [room(3), room(2), room(1)], moreRooms: false });
    show();
    fireEvent.click(await screen.findByRole("button", { name: "Load more meetings" }));
    expect(await screen.findByRole("option", { name: "All (3)" })).toBeTruthy();
    expect(recap).toHaveBeenLastCalledWith("m1", 100);
    expect(screen.queryByRole("button", { name: "Load more meetings" })).toBeNull();
  });

  it("shares the recap with the people picked (T-881)", async () => {
    recap.mockResolvedValue({ meetingId: "m1", title: "Weekly", conversationId: "chat-m1", chatMessages: 0, questions: 0, answeredQuestions: 0,
      canSeeAttendance: false, rooms: [], polls: [], notes: null });
    shareRecap.mockResolvedValue(1);
    show();
    fireEvent.click(await screen.findByRole("button", { name: "Share" }));
    const panel = screen.getByRole("group", { name: "Share" });
    fireEvent.change(within(panel).getByRole("textbox"), { target: { value: "cat" } });
    fireEvent.click(await within(panel).findByText("Cat Tran"));
    fireEvent.click(within(panel).getByRole("button", { name: "Share" }));
    expect(await screen.findByText("Shared. 1 new person can open the recap.")).toBeTruthy();
    expect(shareRecap).toHaveBeenCalledWith("m1", ["u-cat"]);
  });

  it("shows organisers who the recap is shared with and takes it back (T-921)", async () => {
    recap.mockResolvedValue({ meetingId: "m1", title: "Weekly", conversationId: "chat-m1", chatMessages: 0, questions: 0, answeredQuestions: 0,
      canSeeAttendance: true, rooms: [], polls: [], notes: null });
    shares.mockResolvedValueOnce([{ userId: "u-cat", displayName: "Cat Tran" }]);
    show();
    fireEvent.click(await screen.findByRole("button", { name: "Share" }));
    fireEvent.click(await screen.findByRole("button", { name: "Stop sharing with Cat Tran" }));
    await waitFor(() => expect(screen.queryByRole("region", { name: "Shared with" })).toBeNull());
    expect(stopSharing).toHaveBeenCalledWith("m1", "u-cat");
  });

  it("lets organisers answer those who asked for the recap (T-882)", async () => {
    recap.mockResolvedValue({ meetingId: "m1", title: "Weekly", conversationId: "chat-m1", chatMessages: 0, questions: 0, answeredQuestions: 0,
      canSeeAttendance: true, rooms: [], polls: [], notes: null });
    accessRequests.mockResolvedValueOnce([{ userId: "u-dan", displayName: "Dan", requestedAt: "2026-12-21T02:00:00Z" }]).mockResolvedValue([]);
    show();
    fireEvent.click(await screen.findByRole("button", { name: "Share with Dan" }));
    expect(answerAccess).toHaveBeenCalledWith("m1", "u-dan", true);
    await waitFor(() => expect(screen.queryByRole("region", { name: "Asked for access" })).toBeNull());
  });

  it("copies a link that opens the recap (T-878)", async () => {
    recap.mockResolvedValue({ meetingId: "m1", title: "Weekly", conversationId: "chat-m1", chatMessages: 0, questions: 0, answeredQuestions: 0,
      canSeeAttendance: false, rooms: [], polls: [], notes: null });
    const writeText = vi.fn(() => Promise.resolve());
    Object.defineProperty(navigator, "clipboard", { value: { writeText }, configurable: true });
    show();
    fireEvent.click(await screen.findByRole("button", { name: "Copy link" }));
    expect(await screen.findByText(/Link copied/)).toBeTruthy();
    expect(writeText).toHaveBeenCalledWith(`${window.location.origin}/calendar?recap=m1`);
  });

  it("lists the files shared in the meeting's chat (T-728)", async () => {
    recap.mockResolvedValue({ meetingId: "m1", title: "Weekly", conversationId: "chat-m1", chatMessages: 1, questions: 0, answeredQuestions: 0,
      canSeeAttendance: false, rooms: [], polls: [], notes: null });
    chatFiles.mockResolvedValue([{ fileId: "f1", name: "budget.xlsx", size: 2048, contentType: "application/vnd.ms-excel", inline: false,
      messageId: "x", sequence: 3, sentBy: "u1", sentAt: "2026-12-07T02:10:00Z" }]);
    show();
    expect(await screen.findByText("budget.xlsx")).toBeTruthy();
    expect(screen.getByRole("heading", { name: "Shared files" })).toBeTruthy();
    expect(chatFiles).toHaveBeenCalledWith("chat-m1", false);
  });

  it("lets organisers delete the recap content after confirming, and shows the recordings as deleted (T-340)", async () => {
    const base = { meetingId: "m1", title: "Weekly", conversationId: "chat-m1", chatMessages: 2, questions: 0, answeredQuestions: 0, rooms: [], polls: [] };
    recap.mockResolvedValueOnce({ ...base, canSeeAttendance: true, notes: { html: "<p>Secret plan</p>", text: "Secret plan", version: 1 },
      recordings: [{ id: "r1", callId: "c1", status: 2, startedAt: "2026-12-07T02:00:00Z", durationMs: 60000, expiresAt: null }] })
      .mockResolvedValue({ ...base, canSeeAttendance: true, notes: { html: "", text: "", version: 2 },
        recordings: [{ id: "r1", callId: "c1", status: 5, startedAt: "2026-12-07T02:00:00Z", durationMs: 60000, expiresAt: null }] });
    deleteRecap.mockResolvedValue(2);
    const confirm = vi.spyOn(window, "confirm").mockReturnValueOnce(false).mockReturnValueOnce(true);
    show();
    expect(await screen.findByText("Secret plan")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "More options" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Delete recap content" }));
    expect(deleteRecap).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "More options" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Delete recap content" }));
    await waitFor(() => expect(deleteRecap).toHaveBeenCalledWith("m1"));
    expect(await screen.findByText("deleted")).toBeTruthy();
    expect(screen.queryByText("Secret plan")).toBeNull();
    confirm.mockRestore();
  });

  it("offers no deleting to attendees", async () => {
    recap.mockResolvedValue({ meetingId: "m1", title: "Weekly", conversationId: "c", chatMessages: 0, questions: 0, answeredQuestions: 0, rooms: [], polls: [],
      canSeeAttendance: false, notes: null });
    show();
    expect(await screen.findByText(/0 messages|No messages/)).toBeTruthy();
    expect(screen.queryByRole("button", { name: "More options" })).toBeNull();
  });

  it("lists the meeting's recordings: a ready one opens the player, an expired one says so", async () => {
    recap.mockResolvedValue({ meetingId: "m1", title: "Weekly", conversationId: "chat-m1", chatMessages: 0, questions: 0, answeredQuestions: 0,
      canSeeAttendance: false, rooms: [], notes: null, polls: [],
      recordings: [
        { id: "r1", callId: "c1", status: 2, startedAt: "2026-12-07T02:00:00Z", durationMs: 125_000, expiresAt: "2027-04-06T02:00:00Z" },
        { id: "r0", callId: "c0", status: 4, startedAt: "2026-08-01T02:00:00Z", durationMs: 60_000, expiresAt: "2026-11-29T02:00:00Z" },
      ] });
    show();
    expect(await screen.findByRole("button", { name: "Watch the recording" })).toBeTruthy();
    expect(screen.getByText("expired")).toBeTruthy();
    expect(screen.getByText(/2:05/)).toBeTruthy();
  });

  it("says when nothing happened yet and hides attendance from people who do not run the meeting", async () => {
    recap.mockResolvedValue({ meetingId: "m1", title: "Weekly", conversationId: "chat-m1", chatMessages: 0, questions: 0, answeredQuestions: 0,
      canSeeAttendance: false, rooms: [], notes: null, polls: [] });
    show();
    expect(await screen.findByText("The meeting has not met yet.")).toBeTruthy();
    expect(screen.getByText("No notes.")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Attendance" })).toBeNull();
  });
});

describe("publishing a town hall's recording (T-1044)", () => {
  const withRecording = (extra: object) => ({ meetingId: "m1", title: "Weekly", conversationId: "chat-m1", rooms: [], chatMessages: 0, notes: null, questions: 0,
    answeredQuestions: 0, polls: [], canSeeAttendance: false,
    recordings: [{ id: "r1", callId: "c1", status: 2, startedAt: "2026-12-20T09:00:00Z", durationMs: 60000, expiresAt: null }], ...extra });

  it("publishes after asking, says so, and takes it back", async () => {
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(false);
    recap.mockResolvedValue(withRecording({ publishesRecording: true }) as never);
    show();
    const publish = await screen.findByRole("button", { name: "Publish" });
    fireEvent.click(publish);
    expect(publishRecording).not.toHaveBeenCalled();
    confirm.mockReturnValue(true);
    recap.mockResolvedValue(withRecording({ publishesRecording: true, publishedRecordingId: "r1" }) as never);
    fireEvent.click(publish);
    await waitFor(() => expect(publishRecording).toHaveBeenCalledWith("m1", "r1"));
    fireEvent.click(await screen.findByRole("button", { name: "Stop publishing" }));
    await waitFor(() => expect(publishRecording).toHaveBeenLastCalledWith("m1", null));
    confirm.mockRestore();
  });

  it("offers it to no one else", async () => {
    recap.mockResolvedValue(withRecording({}) as never);
    show();
    await screen.findByRole("region", { name: "Recordings" });
    expect(screen.queryByRole("button", { name: "Publish" })).toBeNull();
  });
});
