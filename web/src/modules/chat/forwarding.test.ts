import { beforeEach, describe, expect, it, vi } from "vitest";
import { ApiError } from "../../api/errors";
import type { Team } from "../../api/types";
import { channelTargets, forwardMessages } from "./forwarding";

const api = vi.hoisted(() => ({ createPost: vi.fn(), sendMessage: vi.fn(), copyFileToChat: vi.fn(), copyFileToChannel: vi.fn() }));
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

  it("takes the files along as copies in the new place, made once although the first answer was lost (T-1011)", async () => {
    let made = 0;
    api.copyFileToChat.mockImplementation(() => Promise.resolve({ id: `copy${++made}` }));
    api.copyFileToChannel.mockResolvedValue({ id: "in-channel" });
    const withFiles = [{ conversationId: "p1", messageId: "m1", fileIds: ["f1", "f2"] }, { conversationId: "p1", messageId: "m2", fileIds: [] }];
    api.sendMessage.mockRejectedValueOnce(new Error("lost"));
    await expect(forwardMessages(withFiles, "c3", "", () => null)).rejects.toThrow("lost");
    await forwardMessages(withFiles, "c3", "", () => null);
    expect(api.copyFileToChat.mock.calls).toEqual([["c3", "f1"], ["c3", "f2"]]);
    const plain = [{ conversationId: "p1", messageId: "m1" }, { conversationId: "p1", messageId: "m2" }];
    expect(api.sendMessage).toHaveBeenLastCalledWith("c3", expect.any(String), "", { forward: plain, attachmentIds: ["copy1", "copy2"] });
    // A copy goes with one message: forwarded again, or after a refusal, new ones are made.
    api.sendMessage.mockRejectedValueOnce(new ApiError(403, "policy_denied", "No"));
    await expect(forwardMessages(withFiles, "c3", "", () => null)).rejects.toThrow();
    await forwardMessages(withFiles, "c3", "", () => null);
    expect(api.sendMessage.mock.lastCall![3]).toEqual({ forward: plain, attachmentIds: ["copy5", "copy6"] });
    await forwardMessages(withFiles.slice(0, 1), "channel:t1:k1", "", () => null);
    expect(api.copyFileToChannel).toHaveBeenCalledWith("t1", "k1", "f1");
    expect(api.createPost.mock.lastCall![6]).toEqual(["in-channel", "in-channel"]);
  });

  it("asks why when a data policy allows a reason, and keeps the message's id on a second try", async () => {
    api.sendMessage.mockRejectedValueOnce(new ApiError(422, "dlp_override_needed", "Why?")).mockRejectedValueOnce(new Error("lost"));
    await expect(forwardMessages(sources, "c2", "", () => "agreed")).rejects.toThrow("lost");
    await forwardMessages(sources, "c2", "", () => null);
    expect(api.sendMessage.mock.calls[1]![3]).toEqual({ forward: sources, dlpOverrideReason: "agreed" });
    expect(new Set(api.sendMessage.mock.calls.map((call) => call[1] as string)).size).toBe(1);
  });
});
