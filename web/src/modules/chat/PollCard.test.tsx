import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { PollCard } from "./PollCard";
import { PollDialog } from "./PollDialog";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
vi.mock("../../realtime/gateway", () => ({ onEvent: () => () => undefined }));
const { pollsApi } = vi.hoisted(() => ({ pollsApi: { results: vi.fn(), vote: vi.fn(), close: vi.fn(), exportCsv: vi.fn() } }));
vi.mock("../../api/polls", () => ({ pollsApi }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const poll = { id: "p1", question: "Lunch?", options: [{ id: 1, text: "Pho" }, { id: 2, text: "Rice" }], multipleSelections: false,
  recordNames: true, shareResults: true, closed: false, createdBy: "ann" };
const base = { pollId: "p1", closed: false, isCreator: false, myChoices: [], responses: 0, counts: null, voters: null };

describe("poll card", () => {
  it("votes, then shows the shared results", async () => {
    pollsApi.results.mockResolvedValue(base);
    pollsApi.vote.mockResolvedValue({ ...base, myChoices: [2], responses: 1, counts: { 2: 1 } });
    render(<PollCard poll={poll} />);
    await waitFor(() => expect(pollsApi.results).toHaveBeenCalledWith("p1"));
    fireEvent.click(screen.getByRole("radio", { name: "Rice" }));
    fireEvent.click(screen.getByRole("button", { name: "poll.vote" }));
    await waitFor(() => expect(pollsApi.vote).toHaveBeenCalledWith("p1", [2]));
    expect(await screen.findAllByLabelText("poll.share")).toHaveLength(2);
    expect(screen.getByRole("button", { name: "poll.change" })).toBeTruthy();
  });

  it("is closed past its deadline, and its creator downloads the results", async () => {
    pollsApi.results.mockResolvedValue({ ...base, isCreator: true, closesAt: new Date(Date.now() - 1000).toISOString() });
    pollsApi.exportCsv.mockResolvedValue(new Blob(["x"]));
    URL.createObjectURL = vi.fn(() => "blob:x");
    URL.revokeObjectURL = vi.fn();
    render(<PollCard poll={{ ...poll, closesAt: new Date(Date.now() - 1000).toISOString() }} />);
    expect(await screen.findByText("poll.closed")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "poll.vote" })).toBeNull();
    fireEvent.click(await screen.findByRole("button", { name: "poll.export" }));
    await waitFor(() => expect(pollsApi.exportCsv).toHaveBeenCalledWith("p1"));
  });

  it("lets the creator see who voted and close it", async () => {
    pollsApi.results.mockResolvedValue({ ...base, isCreator: true, responses: 1, counts: { 1: 1 }, voters: [{ userId: "ben", displayName: "Ben", choices: [1] }] });
    pollsApi.close.mockResolvedValue({ ...base, isCreator: true, closed: true, responses: 1, counts: { 1: 1 }, voters: [] });
    render(<PollCard poll={poll} />);
    expect(await screen.findByText("Ben: Pho")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "poll.close" }));
    expect(await screen.findByText("poll.closed")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "poll.vote" })).toBeNull();
  });
});

describe("poll dialog", () => {
  it("needs a question and two answers, then sends the poll", async () => {
    const onCreate = vi.fn().mockResolvedValue(undefined);
    render(<PollDialog open onCreate={onCreate} onClose={vi.fn()} />);
    const send = screen.getByRole("button", { name: "poll.send" });
    expect((send as HTMLButtonElement).disabled).toBe(true);
    fireEvent.change(screen.getByRole("textbox", { name: "poll.question" }), { target: { value: " Lunch? " } });
    const options = screen.getAllByRole("textbox", { name: "poll.option" });
    fireEvent.change(options[0]!, { target: { value: "Pho" } });
    fireEvent.change(options[1]!, { target: { value: "Rice" } });
    fireEvent.click(screen.getByRole("checkbox", { name: "poll.multiple" }));
    fireEvent.click(send);
    await waitFor(() => expect(onCreate).toHaveBeenCalledWith({ question: "Lunch?", options: ["Pho", "Rice"], multipleSelections: true, recordNames: false, shareResults: true, closesAt: null }));
  });
});
