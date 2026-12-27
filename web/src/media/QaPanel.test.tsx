import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";
import type { MeetingQuestion } from "../api/meetings";

const handlers = new Set<(event: { type: string; payload: unknown }) => void>();
vi.mock("../realtime/gateway", () => ({
  onEvent: (handler: (event: { type: string; payload: unknown }) => void) => { handlers.add(handler); return () => handlers.delete(handler); },
}));
const questions = vi.fn();
const ask = vi.fn();
const vote = vi.fn();
const moderateQuestion = vi.fn();
const reply = vi.fn();
const options = vi.fn();
const questionsCsv = vi.fn();
const reactToQuestion = vi.fn();
const archiveQuestions = vi.fn();
vi.mock("../api/meetings", async (original) => ({
  ...(await original<typeof import("../api/meetings")>()),
  meetingsApi: {
    questions: (id: string) => questions(id), ask: (id: string, text: string, anonymous?: boolean) => anonymous ? ask(id, text, true) : ask(id, text),
    options: (id: string) => options(id), vote: (id: string, on: boolean) => vote(id, on),
    moderateQuestion: (id: string, action: string) => moderateQuestion(id, action),
    reply: (id: string, text: string, asOrganizer: boolean, anonymous?: boolean) => anonymous ? reply(id, text, asOrganizer, true) : reply(id, text, asOrganizer),
    archiveQuestions: (id: string) => archiveQuestions(id),
    questionsCsv: (id: string) => questionsCsv(id),
    reactToQuestion: (id: string, emoji: string, on: boolean) => reactToQuestion(id, emoji, on),
  },
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); handlers.clear(); });
options.mockResolvedValue({});

const { QaPanel } = await import("./QaPanel");

const q = (id: string, text: string, change: Partial<MeetingQuestion> = {}): MeetingQuestion => ({
  id, authorId: "a", authorName: "An", text, state: 1, answered: false, votes: 0, votedByMe: false, askedAt: `2026-12-06T08:00:0${id.length}Z`, ...change,
});

describe("meeting Q&A", () => {
  it("tells attendees the Q&A is off while those running the meeting still use it (T-172)", async () => {
    options.mockResolvedValue({ qaOff: true });
    questions.mockResolvedValue([q("1", "Kept?")]);
    render(<QaPanel meetingId="m1" organizer={false} onClose={() => undefined} />);
    expect(await screen.findByText("Q&A is turned off for this meeting.")).toBeTruthy();
    expect(screen.queryByRole("textbox", { name: "Ask a question" })).toBeNull();
    cleanup();
    render(<QaPanel meetingId="m1" organizer onClose={() => undefined} />);
    expect(await screen.findByText("Kept?")).toBeTruthy();
    expect(screen.getByText("Q&A is turned off for this meeting.")).toBeTruthy();
    options.mockResolvedValue({});
  });

  it("leaves asking to those who manage the Q&A when questions are off (T-657)", async () => {
    options.mockResolvedValue({ qaQuestionsOff: true });
    questions.mockResolvedValue([q("1", "Open?")]);
    render(<QaPanel meetingId="m1" organizer={false} onClose={() => undefined} />);
    expect(await screen.findByText(/Only organisers can post questions here/)).toBeTruthy();
    expect(screen.queryByRole("textbox", { name: "Ask a question" })).toBeNull();
    expect(screen.getByText("Open?")).toBeTruthy();
    cleanup();
    render(<QaPanel meetingId="m1" organizer onClose={() => undefined} />);
    expect(await screen.findByRole("textbox", { name: "Ask a question" })).toBeTruthy();
    options.mockResolvedValue({});
  });

  it("offers Reply only to those who manage the Q&A when replies are off (T-656)", async () => {
    options.mockResolvedValue({ qaRepliesOff: true });
    questions.mockResolvedValue([q("1", "Open?")]);
    render(<QaPanel meetingId="m1" organizer={false} onClose={() => undefined} />);
    expect(await screen.findByText("Open?")).toBeTruthy();
    await waitFor(() => expect(screen.queryByRole("button", { name: "Reply" })).toBeNull());
    cleanup();
    render(<QaPanel meetingId="m1" organizer onClose={() => undefined} />);
    expect(await screen.findByRole("button", { name: "Reply" })).toBeTruthy();
    options.mockResolvedValue({});
  });

  it("lets those running the meeting export the Q&A as CSV, and no one else (T-172)", async () => {
    questions.mockResolvedValue([]);
    questionsCsv.mockResolvedValue(new Blob(["Question"], { type: "text/csv" }));
    URL.createObjectURL = vi.fn(() => "blob:qa");
    URL.revokeObjectURL = vi.fn();
    const click = vi.spyOn(HTMLAnchorElement.prototype, "click").mockImplementation(() => undefined);
    render(<QaPanel meetingId="m1" organizer onClose={() => undefined} />);
    fireEvent.click(await screen.findByRole("button", { name: "Export to CSV" }));
    await waitFor(() => expect(click).toHaveBeenCalled());
    expect(questionsCsv).toHaveBeenCalledWith("m1");
    cleanup();
    render(<QaPanel meetingId="m1" organizer={false} presenter onClose={() => undefined} />);
    await screen.findByText("No questions yet.");
    expect(screen.queryByRole("button", { name: "Export to CSV" })).toBeNull();
    click.mockRestore();
  });

  it("asks anonymously when the meeting allows it and names nobody on anonymous questions (T-172)", async () => {
    options.mockResolvedValue({ qaAnonymousPosts: true });
    questions.mockResolvedValue([q("1", "Salaries?", { anonymous: true, authorId: "", authorName: "" }), q("22", "Mine?", { anonymous: true, mine: true, authorName: "" })]);
    ask.mockResolvedValue(q("333", "Bonus?", { anonymous: true, mine: true, authorName: "" }));
    render(<QaPanel meetingId="m1" organizer={false} onClose={() => undefined} />);
    expect(await screen.findByText("Anonymous")).toBeTruthy();
    expect(screen.getByText("Anonymous (you)")).toBeTruthy();
    fireEvent.click(await screen.findByRole("checkbox", { name: "Ask anonymously" }));
    fireEvent.change(screen.getByRole("textbox", { name: "Ask a question" }), { target: { value: "Bonus?" } });
    fireEvent.click(screen.getByRole("button", { name: "Ask" }));
    await waitFor(() => expect(ask).toHaveBeenCalledWith("m1", "Bonus?", true));
    options.mockResolvedValue({});
  });

  it("lists unanswered questions by votes, votes, asks, and refetches on the meeting's event", async () => {
    questions.mockResolvedValueOnce([q("1", "Budget?", { votes: 1 }), q("22", "Dates?", { votes: 3 }), q("333", "Done one", { votes: 9, answered: true })]);
    vote.mockResolvedValue(q("1", "Budget?", { votes: 2, votedByMe: true }));
    ask.mockResolvedValue(q("4444", "New one?"));
    render(<QaPanel meetingId="m1" organizer={false} onClose={() => undefined} />);
    await screen.findByText("Dates?");
    expect(screen.getAllByRole("listitem").map((li) => li.querySelector("p")?.textContent)).toEqual(["Dates?", "Budget?", "Done one"]);
    expect(screen.queryByRole("button", { name: "Dismiss" })).toBeNull();

    fireEvent.click(screen.getByRole("button", { name: "Vote for this question (1)" }));
    await waitFor(() => expect(vote).toHaveBeenCalledWith("1", true));
    expect(await screen.findByRole("button", { name: "Take back your vote (2)" })).toBeTruthy();

    fireEvent.change(screen.getByRole("textbox", { name: "Ask a question" }), { target: { value: " New one? " } });
    fireEvent.click(screen.getByRole("button", { name: "Ask" }));
    await waitFor(() => expect(ask).toHaveBeenCalledWith("m1", "New one?"));
    expect(await screen.findByText("New one?")).toBeTruthy();

    questions.mockResolvedValueOnce([q("1", "Budget?")]);
    act(() => handlers.forEach((h) => h({ type: "meeting.qa", payload: { meetingId: "other" } })));
    act(() => handlers.forEach((h) => h({ type: "meeting.qa", payload: { meetingId: "m1" } })));
    await waitFor(() => expect(screen.queryByText("Dates?")).toBeNull());
    expect(questions).toHaveBeenCalledTimes(2);
  });

  it("lets the organiser publish waiting questions, mark answered and dismiss", async () => {
    questions.mockResolvedValueOnce([q("1", "Pending one", { state: 0 }), q("22", "Open one")]);
    moderateQuestion.mockImplementation((id: string, action: string) => Promise.resolve(
      action === "Publish" ? q(id, "Pending one") : q(id, "Open one", { answered: action === "Answered" })));
    render(<QaPanel meetingId="m1" organizer onClose={() => undefined} />);
    const waiting = await screen.findByRole("region", { name: "Waiting for review" });
    fireEvent.click(within(waiting).getByRole("button", { name: "Publish" }));
    await waitFor(() => expect(moderateQuestion).toHaveBeenCalledWith("1", "Publish"));
    await waitFor(() => expect(screen.queryByRole("region", { name: "Waiting for review" })).toBeNull());

    fireEvent.click(screen.getAllByRole("button", { name: "Mark answered" })[0]!);
    await waitFor(() => expect(moderateQuestion).toHaveBeenCalledWith(expect.any(String), "Answered"));
    moderateQuestion.mockResolvedValue(q("22", "Open one"));
    fireEvent.click(screen.getAllByRole("button", { name: "Dismiss" })[0]!);
    await waitFor(() => expect(moderateQuestion).toHaveBeenLastCalledWith(expect.any(String), "Dismiss"));
  });

  it("shows written answers and lets the organiser answer as organiser", async () => {
    questions.mockResolvedValue([q("q1", "When?", { replies: [{ id: "r1", authorId: "", authorName: "", asOrganizer: true, text: "Friday", repliedAt: "" }] })]);
    reply.mockResolvedValue(q("q1", "When?", { replies: [
      { id: "r1", authorId: "", authorName: "", asOrganizer: true, text: "Friday", repliedAt: "" },
      { id: "r2", authorId: "o", authorName: "Olga", asOrganizer: false, text: "At ten", repliedAt: "" }] }));
    render(<QaPanel meetingId="m1" organizer onClose={() => undefined} />);
    const answers = await screen.findByRole("list", { name: "Replies" });
    expect(within(answers).getByText("Organiser")).toBeTruthy();
    expect(within(answers).getByText("Friday")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Reply" }));
    fireEvent.change(screen.getByLabelText("Reply to: When?"), { target: { value: "At ten" } });
    fireEvent.click(screen.getByLabelText("Reply as organiser"));
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(reply).toHaveBeenCalledWith("q1", "At ten", true));
    expect(await screen.findByText("At ten")).toBeTruthy();
  });

  it("adds an emoji to a question and takes back one already chosen (T-873)", async () => {
    questions.mockResolvedValue([q("q1", "Slides?", { reactions: [{ emoji: "❤️", count: 2, mine: true }] })]);
    reactToQuestion.mockImplementation((_id: string, emoji: string, on: boolean) => Promise.resolve(q("q1", "Slides?", {
      reactions: emoji === "👍" ? [{ emoji: "❤️", count: 2, mine: true }, { emoji: "👍", count: 1, mine: true }] : on ? [] : [{ emoji: "❤️", count: 1, mine: false }],
    })));
    render(<QaPanel meetingId="m1" organizer={false} onClose={() => undefined} />);
    const box = await screen.findByRole("group", { name: "Reactions" });
    fireEvent.click(within(box).getByRole("button", { name: "Add a reaction" }));
    fireEvent.click(within(box).getByRole("menuitem", { name: "👍" }));
    await waitFor(() => expect(reactToQuestion).toHaveBeenCalledWith("q1", "👍", true));
    expect(await within(box).findByRole("button", { name: "👍 1" })).toBeTruthy();
    fireEvent.click(within(box).getByRole("button", { name: "❤️ 2" }));
    await waitFor(() => expect(reactToQuestion).toHaveBeenLastCalledWith("q1", "❤️", false));
    expect((await within(box).findByRole("button", { name: "❤️ 1" })).getAttribute("aria-pressed")).toBe("false");
  });

  it("leaves votes and reactions to those who manage the Q&A when the organiser turns them off (T-874)", async () => {
    options.mockResolvedValue({ qaVotesOff: true });
    questions.mockResolvedValue([q("q1", "Slides?", { votes: 3, reactions: [{ emoji: "👏", count: 1, mine: false }] })]);
    render(<QaPanel meetingId="m1" organizer={false} onClose={() => undefined} />);
    const box = await screen.findByRole("group", { name: "Reactions" });
    await waitFor(() => expect((within(box).getByRole("button", { name: "👏 1" }) as HTMLButtonElement).disabled).toBe(true));
    expect(within(box).queryByRole("button", { name: "Add a reaction" })).toBeNull();
    expect((screen.getByRole("button", { name: /3/ }) as HTMLButtonElement).disabled).toBe(true);
    cleanup();
    render(<QaPanel meetingId="m1" organizer onClose={() => undefined} />);
    expect(await screen.findByRole("button", { name: "Add a reaction" })).toBeTruthy();
    options.mockResolvedValue({});
  });

  it("answers a question under review privately, and the person who asked answers back (T-1021)", async () => {
    const privately = { id: "r1", authorId: "", authorName: "", asOrganizer: true, text: "Which day?", repliedAt: "2026-12-28T08:00:00Z", private: true };
    questions.mockResolvedValue([q("q1", "Which room?", { state: 0 }), q("q22", "Layoffs?", { state: 0, anonymous: true })]);
    reply.mockResolvedValue(q("q1", "Which room?", { state: 0, replies: [privately] }));
    render(<QaPanel meetingId="m1" organizer onClose={() => undefined} />);
    // Not to an anonymous question.
    expect(await screen.findAllByRole("button", { name: "Reply privately" })).toHaveLength(1);
    fireEvent.click(screen.getByRole("button", { name: "Reply privately" }));
    expect(screen.getByText(/Private replies are deleted if you publish the question/)).toBeTruthy();
    fireEvent.change(screen.getByRole("textbox", { name: "Reply to: Which room?" }), { target: { value: "Which day?" } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    expect(await screen.findByText(/Organiser · Private/)).toBeTruthy();
    expect(reply).toHaveBeenCalledWith("q1", "Which day?", false);
    cleanup();

    // The person who asked: nothing to answer until someone wrote to them.
    questions.mockResolvedValue([q("q1", "Which room?", { state: 0, mine: true, replies: [privately] }), q("q22", "And when?", { state: 0, mine: true })]);
    render(<QaPanel meetingId="m1" organizer={false} onClose={() => undefined} />);
    expect(await screen.findAllByRole("button", { name: "Reply privately" })).toHaveLength(1);
  });

  it("archives questions, brings them back, and publishes a dismissed one later (T-1021)", async () => {
    questions.mockResolvedValue([q("q1", "First?"), q("q22", "Second?"), q("q333", "Rude?", { state: 2 })]);
    moderateQuestion.mockImplementation((id: string, action: string) => Promise.resolve(
      action === "Publish" ? q(id, "Rude?") : q(id, "First?", { archived: action === "Archive" })));
    archiveQuestions.mockResolvedValue([q("q22", "Second?", { archived: true })]);
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(true);
    render(<QaPanel meetingId="m1" organizer onClose={() => undefined} />);
    const first = (await screen.findByText("First?")).closest("li") as HTMLElement;
    fireEvent.click(within(first).getByRole("button", { name: "Archive" }));
    await waitFor(() => expect(screen.queryByText("First?")).toBeNull());
    fireEvent.click(screen.getByRole("button", { name: "Archive all" }));
    expect(await screen.findByText("No questions yet.")).toBeTruthy();
    expect(confirm).toHaveBeenCalledOnce();

    fireEvent.change(screen.getByRole("combobox", { name: "Show" }), { target: { value: "archived" } });
    expect(screen.getByText("Second?")).toBeTruthy();
    const archived = screen.getByText("First?").closest("li") as HTMLElement;
    expect(within(archived).queryByRole("button", { name: /Vote/ })).toBeNull();
    fireEvent.click(within(archived).getByRole("button", { name: "Move back to questions" }));
    await waitFor(() => expect(screen.queryByText("First?")).toBeNull());

    fireEvent.change(screen.getByRole("combobox", { name: "Show" }), { target: { value: "dismissed" } });
    fireEvent.click(within(screen.getByText("Rude?").closest("li") as HTMLElement).getByRole("button", { name: "Publish" }));
    expect(await screen.findByText("No dismissed questions.")).toBeTruthy();
    fireEvent.change(screen.getByRole("combobox", { name: "Show" }), { target: { value: "feed" } });
    expect(screen.getByText("First?")).toBeTruthy();
    expect(screen.getByText("Rude?")).toBeTruthy();
    confirm.mockRestore();
  });

  it("sorts by votes and replies anonymously where that is allowed (T-1021)", async () => {
    options.mockResolvedValue({ qaAnonymousComments: true });
    questions.mockResolvedValue([q("q1", "Open?", { votes: 1 }), q("q22", "Done?", { votes: 5, answered: true })]);
    reply.mockResolvedValue(q("q1", "Open?", { replies: [{ id: "r1", authorId: "", authorName: "", asOrganizer: false, text: "Badly", repliedAt: "", anonymous: true, mine: true }] }));
    render(<QaPanel meetingId="m1" organizer={false} onClose={() => undefined} />);
    const order = () => screen.getAllByText(/\?$/).map((p) => p.textContent);
    await screen.findByText("Open?");
    expect(order()).toEqual(["Open?", "Done?"]);
    fireEvent.change(screen.getByRole("combobox", { name: "Sort by" }), { target: { value: "votes" } });
    expect(order()).toEqual(["Done?", "Open?"]);
    expect(screen.queryByRole("combobox", { name: "Show" })).toBeNull();
    fireEvent.click(within(screen.getByText("Open?").closest("li") as HTMLElement).getByRole("button", { name: "Reply" }));
    fireEvent.click(await screen.findByRole("checkbox", { name: "Reply anonymously" }));
    fireEvent.change(screen.getByRole("textbox", { name: "Reply to: Open?" }), { target: { value: "Badly" } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    expect(await screen.findByText("Anonymous (you)")).toBeTruthy();
    expect(reply).toHaveBeenCalledWith("q1", "Badly", false, true);
    options.mockResolvedValue({});
  });

  it("offers answering as organiser only to those running the meeting, not to a presenter who manages the Q&A (BUG-373)", async () => {
    options.mockResolvedValue({ qaPresentersManage: true });
    questions.mockResolvedValue([q("q1", "Open?")]);
    render(<QaPanel meetingId="m1" organizer={false} presenter onClose={() => undefined} />);
    expect(await screen.findByRole("button", { name: "Archive" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Reply" }));
    expect(screen.queryByRole("checkbox", { name: "Reply as organiser" })).toBeNull();
    options.mockResolvedValue({});
  });
});
