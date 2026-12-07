import { describe, expect, it } from "vitest";
import { appBar } from "./apps";

const keys = (apps: { key: string }[]) => apps.map((a) => a.key);

describe("the app bar (T-237)", () => {
  it("pins every app in BlueChat's order without a policy", () => {
    const bar = appBar(undefined, {});
    expect(keys(bar.pinned)).toEqual(["activity", "chat", "teams", "calendar", "calls", "files", "apps"]);
    expect(bar.more).toEqual([]);
  });

  it("follows the admin's order, then drops my unpinned apps and adds my own pins below", () => {
    const setup = { pinnedApps: ["calls", "chat", "calendar"], userPinning: true };
    const bar = appBar(setup, { unpinnedApps: ["chat"], pinnedApps: ["files", "calls"] });
    expect(keys(bar.pinned)).toEqual(["calls", "calendar", "files"]);
    expect(keys(bar.more)).toEqual(["activity", "chat", "teams", "apps"]);
  });

  it("keeps only the admin's pins when people may not pin", () => {
    const bar = appBar({ pinnedApps: ["chat", "calls"], userPinning: false }, { unpinnedApps: ["chat"], pinnedApps: ["files"] });
    expect(keys(bar.pinned)).toEqual(["chat", "calls"]);
  });
});
