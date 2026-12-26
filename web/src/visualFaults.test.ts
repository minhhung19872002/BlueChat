import { readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, it } from "vitest";

// jsdom lays nothing out, so these keep the rules that a real browser showed to be needed (each was measured in Chromium at 375×812 and
// 1366×768; the bug rows in docs/08 say how).
const rules = (file: string) => {
  const css = readFileSync(join(__dirname, file), "utf8").replace(/\/\*[\s\S]*?\*\//g, "");
  const all = [...css.matchAll(/([^{}]*)\{([^{}]*)\}/g)].map((m) => ({ selector: (m[1] ?? "").trim(), body: m[2] ?? "" }));
  /** What every rule of exactly this selector says, media queries included. */
  return (selector: string) => all.filter((rule) => rule.selector === selector).map((rule) => rule.body).join(";");
};
const oneColumn = /grid-template-columns:\s*minmax\(0,\s*1fr\)/;

describe("nothing wider than its frame", () => {
  it("a long line of code scrolls in its box, not the whole chat (BUG-256)", () => {
    expect(rules("modules/chat/ChatWorkspace.css")(".bc-chat-messages")).toMatch(oneColumn);
    expect(rules("modules/chat/ChatWorkspace.css")(".bc-chat-message-slot")).toMatch(oneColumn);
  });

  it("a channel's post and its replies are no wider than their column (BUG-269)", () => {
    expect(rules("modules/teams/ChannelPosts.css")(".bc-post")).toMatch(oneColumn);
    expect(rules("modules/teams/TeamsWorkspace.css")(".bc-post-message")).toMatch(oneColumn);
  });

  it("text written with formatting is drawn as such wherever it is shown (BUG-269)", () => {
    for (const file of ["modules/teams/ChannelPosts.tsx", "modules/teams/ChannelNotePanel.tsx", "modules/calendar/MeetingDetails.tsx", "modules/calendar/RecapDialog.tsx",
      "modules/webinars/WebinarPage.tsx", "modules/chat/ChatMessageItem.tsx"])
      for (const [tag] of readFileSync(join(__dirname, file), "utf8").matchAll(/<SafeHtml [^>]*>/g)) expect(tag, file).toContain("bc-message-body");
  });

  it("the pin leaves the pinned message the whole bar (BUG-257)", () => {
    const css = rules("modules/chat/ChatWorkspace.css");
    expect(css(".bc-chat-pinned span, .bc-chat-replying q")).toBe("");
    expect(css(".bc-chat-pinned span:not(.anticon), .bc-chat-replying q")).toMatch(/flex:\s*1/);
  });

  it("an event's buttons wrap, and the search page's lists stay inside the screen (BUG-258)", () => {
    expect(rules("modules/events/EventsPage.css")(".bc-event-actions")).toMatch(/flex-wrap:\s*wrap/);
    expect(rules("styles.css")(".bc-search-page .bc-search-filters label")).toMatch(/max-inline-size:\s*100%/);
    expect(rules("modules/calls/CallsPage.css")(".bc-calls-delegators li")).toMatch(/flex-wrap:\s*wrap/);
    expect(rules("modules/admin/AdminPage.css")(".bc-admin label.bc-admin-pick")).toMatch(oneColumn);
  });

  it("a list with a long choice stays inside a meeting dialog, a call's device menu and the page before joining (BUG-260, BUG-265)", () => {
    expect(rules("modules/calendar/CalendarWorkspace.css")(".bc-meeting-dialog label")).toMatch(oneColumn);
    expect(rules("media/calls.css")(".bc-call-device-menu label")).toMatch(oneColumn);
    expect(rules("media/calls.css")(".bc-prejoin-devices label")).toMatch(oneColumn);
  });

  it("the lobby notice keeps its buttons and its message box on the screen (BUG-263)", () => {
    expect(rules("media/calls.css")(".bc-call-lobby-list")).toMatch(oneColumn);
    expect(rules("media/calls.css")(".bc-lobby-chat")).toMatch(oneColumn);
  });
});

describe("menus and forms on a phone", () => {
  it("the calendar's filter opens from the edge of its controls, not from its button near the screen's edge (BUG-261)", () => {
    const css = readFileSync(join(__dirname, "modules/calendar/CalendarWorkspace.css"), "utf8");
    const phone = css.slice(css.indexOf("The calendar on a phone"));
    expect(phone).toMatch(/\.bc-calendar-saved-views, \.bc-calendar-filter \{ position: static/);
    expect(rules("modules/calendar/CalendarWorkspace.css")(".bc-calendar-showas select")).toMatch(/min-inline-size:\s*0/);
  });

  it("print, share and edit in the calendar put each field under its name (BUG-266)", () => {
    for (const file of ["PrintCalendarDialog.tsx", "SharedCalendars.tsx"])
      for (const [tag] of readFileSync(join(__dirname, "modules/calendar", file), "utf8").matchAll(/<Modal [^>]*>/g)) expect(tag, file).toContain("bc-calendar-form");
    expect(rules("modules/calendar/CalendarWorkspace.css")(".bc-calendar-form :is(.ant-modal-body, .bc-calendar-edit-event, label)")).toMatch(oneColumn);
  });

  it("the round buttons of chats and channels are big enough for a finger (BUG-268)", () => {
    const css = readFileSync(join(__dirname, "modules/chat/ChatWorkspace.css"), "utf8");
    expect(css.slice(css.indexOf("@media (max-width: 720px)"))).toMatch(/\.bc-chat-action, \.bc-chat-filter \{ min-block-size: 2rem/);
  });
});

describe("readable and apart", () => {
  it("a missed call's red is not made fainter (BUG-259)", () => {
    expect(rules("modules/calls/CallsPage.css")(".bc-calls-missed .bc-calls-who span")).toMatch(/opacity:\s*1/);
  });

  it("a pointed-at app on the bar has the text colour made for its highlight (BUG-259)", () => {
    expect(rules("styles.css")(".bc-rail-link:hover")).toMatch(/color:\s*var\(--bc-onRailActive\)/);
  });

  it("days of the month before and after are muted, not faded (BUG-259)", () => {
    const css = rules("modules/calendar/CalendarWorkspace.css");
    expect(css(".bc-calendar-month-day.is-outside")).toMatch(/color:\s*var\(--bc-textMuted\)/);
    expect(css(".bc-calendar-month-day.is-outside")).not.toMatch(/opacity/);
  });

  it("dialogs have a line round them, black on black in high contrast too (BUG-262)", () => {
    expect(rules("modules/calendar/CalendarWorkspace.css")(".bc-meeting-dialog")).toMatch(/border:\s*1px solid var\(--bc-border\)/);
    expect(rules("styles.css")(".ant-dropdown .ant-dropdown-menu, .ant-popover .ant-popover-inner, .ant-modal .ant-modal-content")).toMatch(/border:/);
  });

  it("a meeting's label has a line of its own above how many people are in the call (BUG-264)", () => {
    expect(rules("media/calls.css")(".bc-call:not([data-mini]):has(> .bc-call-label)")).toMatch(/padding-block-start/);
  });
});
