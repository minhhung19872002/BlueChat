import { cleanup, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import "../../i18n";
import { ChatMessageItem } from "./ChatMessageItem";
import { trustOf } from "./TrustBadge";

afterEach(cleanup);

describe("trust badges (T-329)", () => {
  it("names the relationship: external wins over guest, members of the organisation have none", () => {
    expect(trustOf({ isGuest: true, external: true })).toBe("external");
    expect(trustOf({ isGuest: true })).toBe("guest");
    expect(trustOf({ isGuest: false, external: false })).toBeUndefined();
  });

  it("shows the badge by the author of a message", () => {
    render(<ChatMessageItem message={{ id: "m1", author: "Ben", text: "hi", files: [], own: false, authorTrust: "external" }} actions={{}} />);
    expect(screen.getByText("External").getAttribute("title")).toBe("From another organisation");
  });
});
