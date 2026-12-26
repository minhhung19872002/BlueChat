import { beforeEach, describe, expect, it, vi } from "vitest";
import { ApiError } from "../../api/errors";
import type { Team } from "../../api/types";
import { channelTargets, forwardMessages } from "./forwarding";

const api = vi.hoisted(() => ({ createPost: vi.fn(), sendMessage: vi.fn() }));
vi.mock("../../api/client", () => ({ api }));
beforeEach(() => { api.createPost.mockReset().mockResolvedValue({}); api.sendMessage.mockReset().mockResolvedValue({}); });
const sources = [{ conversationId: "p1", messageId: "m1" }];

describe("forwarding", () => {
  it("lists channels, a shared one through the team it lives in, and none of an archived team", () => {
    const teams = [{ id: "t1", name: "Sales", archived: false, channels: [{ id: "k1", name: "General" }, { id: "k2", name: "Joint", hostTeamId: "t9" }] },
      { id: "t2", name: "Old", archived: true, channels: [{ id: "k3", name: "General" }] }] as unknown as Team[];
    expect(channelTargets(teams)).toEqual([{ id: "channel:t1:k1", title: "# General · Sales" }, { id: "channel:t9:k2", title: "# Joint · Sales" }]);
  });

  it("sends a chat message, or a new post for a channel", async () => {
    await forwardMessages(sources, "c1", "look", () => null);
    expect(api.sendMessage).toHaveBeenCalledWith("c1", expect.any(String), "look", { forward: sources });
    await forwardMessages(sources, "channel:t1:k1", "", () => null);
    expect(api.createPost).toHaveBeenCalledWith("t1", "k1", expect.any(String), null, "", null, [], null, undefined, sources);
  });

  it("asks why when a data policy allows a reason, and keeps the message's id on a second try", async () => {
    api.sendMessage.mockRejectedValueOnce(new ApiError(422, "dlp_override_needed", "Why?")).mockRejectedValueOnce(new Error("lost"));
    await expect(forwardMessages(sources, "c2", "", () => "agreed")).rejects.toThrow("lost");
    await forwardMessages(sources, "c2", "", () => null);
    expect(api.sendMessage.mock.calls[1]![3]).toEqual({ forward: sources, dlpOverrideReason: "agreed" });
    expect(new Set(api.sendMessage.mock.calls.map((call) => call[1] as string)).size).toBe(1);
  });
});
