import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { ChannelSearchPanel } from "./ChannelSearchPanel";

afterEach(cleanup);

const hit = (id: string, channelId: string, text: string) => ({
  messageId: id, conversationId: `post-${id}`, sequence: 1, teamId: "t1", channelId, postId: `post-${id}`,
  senderId: "u2", senderName: "Lan", text, sentAt: "2026-12-10T03:00:00Z", place: null,
});

describe("find in channel (T-364)", () => {
  it("searches this channel only, with its filters, and opens the post of a hit", async () => {
    const search = vi.fn().mockResolvedValue({ messages: [hit("a", "c1", "budget for 2027"), hit("b", "other", "budget elsewhere")], people: [], teams: [], files: [] });
    const onOpenPost = vi.fn();
    render(<ChannelSearchPanel teamId="t1" channelId="c1" channelName="General" search={search} onOpenPost={onOpenPost} onClose={() => undefined}
      people={[{ userId: "u3", displayName: "Minh" }, { userId: "u2", displayName: "Lan" }]} />);
    const find = screen.getByRole("button", { name: "Find" }) as HTMLButtonElement;
    expect(find.disabled).toBe(true);
    fireEvent.change(screen.getByRole("textbox", { name: "Words to find" }), { target: { value: "budget" } });
    const sender = screen.getByRole("combobox", { name: "Sent by" }) as HTMLSelectElement;
    expect([...sender.options].map((option) => option.text)).toEqual(["Anyone", "Lan", "Minh"]);
    fireEvent.change(sender, { target: { value: "u2" } });
    fireEvent.change(screen.getByRole("combobox", { name: "Kind of file" }), { target: { value: "spreadsheet" } });
    fireEvent.click(screen.getByRole("checkbox", { name: "Has a file" }));
    fireEvent.change(screen.getByLabelText("From"), { target: { value: "2026-12-01" } });
    fireEvent.change(screen.getByLabelText("To"), { target: { value: "2026-12-10" } });
    fireEvent.click(find);
    const results = await screen.findByRole("list", { name: "Posts and replies found" });
    const filters = search.mock.calls[0]![1];
    expect(search.mock.calls[0]![0]).toBe("budget");
    expect(filters).toMatchObject({ scope: "messages", teamId: "t1", channelId: "c1", hasFile: true, mentionsMe: false, from: "u2", fileType: "spreadsheet" });
    // The last day is included: the search ends at the start of the day after it.
    expect(Date.parse(filters.before) - Date.parse(filters.after)).toBe(10 * 86_400_000);
    expect(results.textContent).toContain("budget for 2027");
    expect(results.textContent).not.toContain("elsewhere");
    fireEvent.click(screen.getByRole("button", { name: /budget for 2027/ }));
    expect(onOpenPost).toHaveBeenCalledWith("post-a");
  });

  it("searches with a filter alone, refuses a backwards range, and says when nothing matches", async () => {
    const search = vi.fn().mockResolvedValue({ messages: [], people: [], teams: [], files: [] });
    render(<ChannelSearchPanel teamId="t1" channelId="c1" channelName="General" search={search} onOpenPost={() => undefined} onClose={() => undefined} />);
    fireEvent.change(screen.getByLabelText("From"), { target: { value: "2026-12-10" } });
    fireEvent.change(screen.getByLabelText("To"), { target: { value: "2026-12-01" } });
    expect(screen.getByRole("alert").textContent).toContain("The first day must come before the last.");
    expect((screen.getByRole("button", { name: "Find" }) as HTMLButtonElement).disabled).toBe(true);
    fireEvent.change(screen.getByLabelText("To"), { target: { value: "" } });
    fireEvent.click(screen.getByRole("button", { name: "Find" }));
    expect((await screen.findByRole("status")).textContent).toContain("No posts or replies match.");
    expect(search).toHaveBeenCalledWith("", expect.objectContaining({ channelId: "c1", after: expect.any(String), before: undefined, from: undefined }));
    // Without the team's people there is nothing to choose from.
    expect(screen.queryByRole("combobox", { name: "Sent by" })).toBeNull();
  });
});
