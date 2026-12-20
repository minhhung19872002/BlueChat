import { describe, expect, it } from "vitest";
import { appBar, barFor } from "./apps";

const keys = (apps: { key: string }[]) => apps.map((a) => a.key);

describe("the app bar (T-237)", () => {
  it("pins every app in BlueChat's order without a policy, Events waiting under More (T-834)", () => {
    const bar = appBar(undefined, {});
    expect(keys(bar.pinned)).toEqual(["activity", "chat", "teams", "calendar", "calls", "files", "apps"]);
    expect(keys(bar.more)).toEqual(["events"]);
  });

  it("follows the admin's order, then drops my unpinned apps and adds my own pins below", () => {
    const setup = { pinnedApps: ["calls", "chat", "calendar"], userPinning: true };
    const bar = appBar(setup, { unpinnedApps: ["chat"], pinnedApps: ["files", "calls"] });
    expect(keys(bar.pinned)).toEqual(["calls", "calendar", "files"]);
    expect(keys(bar.more)).toEqual(["activity", "chat", "teams", "apps", "events"]);
  });

  it("keeps only the admin's pins when people may not pin", () => {
    const bar = appBar({ pinnedApps: ["chat", "calls"], userPinning: false }, { unpinnedApps: ["chat"], pinnedApps: ["files"] });
    expect(keys(bar.pinned)).toEqual(["chat", "calls"]);
  });
});

describe("the phone's bottom bar (D137)", () => {
  it("keeps four apps beside More on a phone and moves the rest under More, ahead of the unpinned apps", () => {
    const bar = appBar({ pinnedApps: ["activity", "chat", "teams", "calendar", "calls", "files"], userPinning: false }, {});
    const phone = barFor(bar.pinned, bar.more, true);
    expect(keys(phone.onBar)).toEqual(["activity", "chat", "teams", "calendar"]);
    expect(keys(phone.more)).toEqual(["calls", "files", "apps", "events"]);
  });

  it("shows every pinned app on a wider screen, and on a phone when five fit without More", () => {
    const all = appBar(undefined, {});
    expect(keys(barFor(all.pinned, all.more, false).onBar)).toHaveLength(7);
    const five = appBar({ pinnedApps: ["activity", "chat", "teams", "calendar", "calls"], userPinning: false }, {});
    const phone = barFor(five.pinned, [], true);
    expect(keys(phone.onBar)).toHaveLength(5);
    expect(phone.more).toEqual([]);
    expect(keys(barFor(five.pinned, five.more, true).onBar)).toHaveLength(4);
  });
});
