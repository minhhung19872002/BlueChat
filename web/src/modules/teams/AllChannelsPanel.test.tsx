import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { ChannelType, TeamRole, TeamVisibility, type Team } from "../../api/types";
import { AllChannelsPanel } from "./AllChannelsPanel";

afterEach(cleanup);

const channel = (id: string, name: string, extra: Partial<Team["channels"][number]> = {}) => ({ id, name, description: null, isGeneral: false, sortOrder: 0,
  hidden: false, pinnedOrder: null, type: ChannelType.Standard, myChannelRole: null, layout: 0, ...extra });
const team: Team = {
  id: "t1", name: "Project", description: null, visibility: TeamVisibility.Private, myRole: TeamRole.Owner, archived: false,
  settings: { membersCanCreateUpdateChannels: true, membersCanDeleteRestoreChannels: true, membersCanCreatePrivateChannels: true, membersCanManageTags: true, membersCanMentionTeam: false, membersCanMentionChannel: false, membersCanManageTabs: true },
  channels: [channel("c1", "General", { isGeneral: true }), channel("c2", "Budget", { hidden: true, lastActivityAt: "2026-12-01T00:00:00Z" }),
    channel("c3", "Design", { recommended: true, lastActivityAt: "2026-12-19T00:00:00Z" }), channel("c4", "Secret", { type: ChannelType.Private })],
};
const names = () => within(screen.getByRole("list")).getAllByRole("listitem").map((item) => item.querySelector("strong")!.textContent);

describe("see all channels (T-740)", () => {
  it("sorts recommended first, by name or by activity, shows hidden channels and lets owners recommend", async () => {
    const onShow = vi.fn().mockResolvedValue(undefined);
    const onRecommend = vi.fn().mockResolvedValue(undefined);
    const onOpen = vi.fn();
    const { rerender } = render(<AllChannelsPanel team={team} isOwner onShow={onShow} onRecommend={onRecommend} onOpen={onOpen} onClose={vi.fn()} />);
    expect(names()).toEqual(["Design", "Budget", "General", "Secret"]);
    const sort = screen.getByRole("combobox");
    fireEvent.change(sort, { target: { value: "za" } });
    expect(names()).toEqual(["Secret", "General", "Design", "Budget"]);
    fireEvent.change(sort, { target: { value: "activity" } });
    expect(names().slice(0, 2)).toEqual(["Design", "Budget"]);
    fireEvent.click(screen.getByRole("button", { name: "Show Budget" }));
    await waitFor(() => expect(onShow).toHaveBeenCalledWith("c2", true));
    fireEvent.click(screen.getByRole("button", { name: "Stop recommending Design" }));
    await waitFor(() => expect(onRecommend).toHaveBeenCalledWith("c3", false));
    // Private channels and the first channel are not recommended to the team.
    expect(screen.queryByRole("button", { name: "Recommend Secret" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Recommend General" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Budget" }));
    expect(onOpen).toHaveBeenCalledWith("c2");
    rerender(<AllChannelsPanel team={team} isOwner={false} onShow={onShow} onRecommend={onRecommend} onOpen={onOpen} onClose={vi.fn()} />);
    expect(screen.queryByRole("button", { name: /Recommend/ })).toBeNull();
  });
});
