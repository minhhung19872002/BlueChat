import { describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
vi.mock("../../api/customEmojis", () => ({ addCustomEmoji: vi.fn(), deleteCustomEmoji: vi.fn(), useCustomEmojis: () => ({ data: null }) }));

const { searchEmoji } = await import("./EmojiPicker");
const { showEmojiPicture } = await import("./RichEditor");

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

  it("puts an organisation emoji's picture before its name, and leaves Unicode ones and failed pictures alone", async () => {
    const option = document.createElement("li");
    option.textContent = ":party:";
    await showEmojiPicture(option, { emoji: ":party:", name: "party", custom: "custom:2" }, async (key) => `blob:${key}`);
    expect(option.firstElementChild?.getAttribute("src")).toBe("blob:custom:2");
    expect(option.textContent).toBe(":party:");
    const plain = document.createElement("li");
    const load = vi.fn();
    await showEmojiPicture(plain, { emoji: "🎉", name: "party popper" }, load);
    expect(load).not.toHaveBeenCalled();
    const broken = document.createElement("li");
    await showEmojiPicture(broken, { emoji: ":gone:", name: "gone", custom: "custom:9" }, async () => { throw new Error("404"); });
    expect(broken.querySelector("img")).toBeNull();
  });

  it("waits for two letters and lists at most eight", async () => {
    expect(await searchEmoji("s")).toEqual([]);
    expect((await searchEmoji("sm")).length).toBeLessThanOrEqual(8);
    expect(await searchEmoji("zzqx")).toEqual([]);
  });
});
