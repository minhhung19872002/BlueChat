import { cleanup, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";

const { presence } = vi.hoisted(() => ({ presence: { value: null as unknown } }));
vi.mock("./presenceStore", () => ({ usePresence: () => presence.value }));
afterEach(cleanup);
const { PeerStatusNote } = await import("./PeerStatusNote");

describe("peer status note", () => {
  it("shows a status message only when the person chose to, and an out-of-office message always", () => {
    presence.value = { userId: "u1", availability: 0, message: "Heads down today", showMessageWhenMessaging: true, outOfOffice: true, outOfOfficeMessage: "Back Monday" };
    render(<PeerStatusNote userId="u1" name="Bo" />);
    expect(screen.getByRole("note").textContent).toContain("Bo is out of office. Back Monday");
    expect(screen.getByRole("note").textContent).toContain("Bo: Heads down today");
    cleanup();
    presence.value = { userId: "u1", availability: 0, message: "private", showMessageWhenMessaging: false, outOfOffice: false, outOfOfficeMessage: null };
    render(<PeerStatusNote userId="u1" name="Bo" />);
    expect(screen.queryByRole("note")).toBeNull();
  });
});
