import { cleanup, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";

const { presence } = vi.hoisted(() => ({ presence: { value: null as unknown } }));
vi.mock("./presenceStore", () => ({ usePresence: () => presence.value }));
afterEach(cleanup);
const { PeerStatusNote, MentionedStatusNotes, mentionedPeople } = await import("./PeerStatusNote");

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

  it("shows the notes of people mentioned with @ while writing, not of @everyone or tags (T-103)", () => {
    const bo = "0193a1b2-0000-7000-8000-000000000001";
    const html = `<p>Hi <span data-type="mention" data-id="${bo}">@Bo</span> <span data-type="mention" data-id="everyone">@everyone</span>`
      + ` <span data-type="mention" data-id="tag:x">@Ops</span> <span data-type="mention" data-id="${bo}">@Bo</span></p>`;
    expect(mentionedPeople(html)).toEqual([bo]);
    expect(mentionedPeople("<p>no mentions</p>")).toEqual([]);
    presence.value = { userId: bo, availability: 0, message: "On leave, ask Ann", showMessageWhenMessaging: true, outOfOffice: false, outOfOfficeMessage: null };
    render(<MentionedStatusNotes html={html} nameOf={() => "Bo"} />);
    expect(screen.getAllByRole("note")).toHaveLength(1);
    expect(screen.getByRole("note").textContent).toContain("Bo: On leave, ask Ann");
  });
});
