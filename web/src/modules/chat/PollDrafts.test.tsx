import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const { pollsApi } = vi.hoisted(() => ({ pollsApi: { drafts: vi.fn(), addDraft: vi.fn(), removeDraft: vi.fn(), launchDraft: vi.fn() } }));
vi.mock("../../api/polls", () => ({ pollsApi }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });
const { PollDrafts } = await import("./PollDrafts");

const draft = (id: string, question: string, launched = false) =>
  ({ id, question, options: ["A", "B"], multipleSelections: false, recordNames: false, shareResults: true, launchedMessageId: launched ? "m" : null });

describe("prepared polls", () => {
  it("are prepared and removed before the meeting", async () => {
    pollsApi.drafts.mockResolvedValue([draft("d1", "Mood?")]);
    pollsApi.removeDraft.mockResolvedValue(true);
    pollsApi.addDraft.mockResolvedValue(draft("d2", "Lunch?"));
    render(<PollDrafts meetingId="m1" mode="prepare" />);
    fireEvent.click(await screen.findByRole("button", { name: "Remove the poll Mood?" }));
    await waitFor(() => expect(pollsApi.removeDraft).toHaveBeenCalledWith("m1", "d1"));
    fireEvent.click(screen.getByRole("button", { name: "Prepare a poll" }));
    fireEvent.change(await screen.findByLabelText("Question"), { target: { value: "Lunch?" } });
    fireEvent.change(screen.getByLabelText("Option 1"), { target: { value: "A" } });
    fireEvent.change(screen.getByLabelText("Option 2"), { target: { value: "B" } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(pollsApi.addDraft).toHaveBeenCalledWith("m1", expect.objectContaining({ question: "Lunch?", options: ["A", "B"] })));
    expect(await screen.findByText("Lunch?")).toBeTruthy();
  });

  it("are launched once during the meeting, and launched ones leave the list", async () => {
    pollsApi.drafts.mockResolvedValue([draft("d1", "Mood?"), draft("d2", "Done", true)]);
    pollsApi.launchDraft.mockResolvedValue(draft("d1", "Mood?", true));
    render(<PollDrafts meetingId="m1" mode="launch" />);
    expect(screen.queryByText("Done")).toBeNull();
    fireEvent.click(await screen.findByRole("button", { name: "Launch" }));
    await waitFor(() => expect(pollsApi.launchDraft).toHaveBeenCalledWith("m1", "d1"));
    await waitFor(() => expect(screen.queryByText("Mood?")).toBeNull());
  });
});
