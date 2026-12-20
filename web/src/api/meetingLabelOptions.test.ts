import { describe, expect, it } from "vitest";
import { lockedBy, withLabel } from "./meetingLabelOptions";
import type { MeetingOptions } from "./meetings";

describe("meeting label options", () => {
  it("a label that enforces end-to-end encryption turns it on and locks it (T-792)", () => {
    const label = { id: "l1", name: "Highly confidential", description: null, default: false, settings: { endToEndEncryption: true } };
    const options = { lobbyBypass: "Organization", presenters: "Everyone", endToEndEncryption: false } as MeetingOptions;
    expect(withLabel(options, label).endToEndEncryption).toBe(true);
    expect(lockedBy(label).has("endToEndEncryption")).toBe(true);
    expect(lockedBy({ ...label, settings: {} }).has("endToEndEncryption")).toBe(false);
  });
});
