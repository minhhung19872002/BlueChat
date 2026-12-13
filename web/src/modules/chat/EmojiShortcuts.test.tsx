import { describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
vi.mock("../../api/customEmojis", () => ({ addCustomEmoji: vi.fn(), deleteCustomEmoji: vi.fn(), useCustomEmojis: () => ({ data: null }) }));

const { searchEmoji } = await import("./EmojiPicker");

describe("emoji shortcuts in the compose box (T-049)", () => {
  it("finds emoji by the start of a word of their English or Vietnamese name, names that start with it first", async () => {
    expect((await searchEmoji("rock"))[0]).toEqual({ emoji: "🪨", name: "rock" });
    expect((await searchEmoji("rocke"))[0]).toEqual({ emoji: "🚀", name: "rocket" });
    const thumbs = await searchEmoji("thumbs");
    expect(thumbs.map((item) => item.emoji)).toContain("👍");
    expect((await searchEmoji("lửa", 200)).some((item) => item.emoji === "🚀")).toBe(true);
  });

  it("offers the organisation's emojis by name, before equally good Unicode ones", async () => {
    const own = [{ key: "custom:1", name: "rocket_team" }, { key: "custom:2", name: "party" }];
    const found = await searchEmoji("rock", 8, own);
    expect(found[0]).toEqual({ emoji: ":rocket_team:", name: "rocket_team", custom: "custom:1" });
    expect(found.some((item) => item.emoji === "🪨")).toBe(true);
    expect((await searchEmoji("team", 8, own))[0]?.custom).toBe("custom:1");
    expect((await searchEmoji("zzqx", 8, own))).toEqual([]);
  });

  it("waits for two letters and lists at most eight", async () => {
    expect(await searchEmoji("s")).toEqual([]);
    expect((await searchEmoji("sm")).length).toBeLessThanOrEqual(8);
    expect(await searchEmoji("zzqx")).toEqual([]);
  });
});
