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

/** The rules a file has for narrow screens or touch, each media block's text one after another. */
const phoneRules = (file: string) => {
  const css = readFileSync(join(__dirname, file), "utf8").replace(/\/\*[\s\S]*?\*\//g, "");
  return [...css.matchAll(/@media \((?:max-width: \d+px|hover: none)\)[^{]*\{((?:[^{}]*\{[^{}]*\})*)/g)].map((m) => m[1]).join("\n");
};
/** WCAG contrast of white on a colour. */
const whiteOn = (hex: string) => {
  const [r, g, b] = [1, 3, 5].map((at) => parseInt(hex.slice(at, at + 2), 16) / 255).map((c) => c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4) as [number, number, number];
  return 1.05 / (0.2126 * r + 0.7152 * g + 0.0722 * b + 0.05);
};

describe("the second look: channels, chat, calls, recordings, admin", () => {
  it("who may send to a channel's e-mail address is one choice under another (BUG-283)", () => {
    expect(rules("modules/teams/TeamsWorkspace.css")(".bc-channel-email-senders")).toMatch(oneColumn);
    expect(readFileSync(join(__dirname, "modules/teams/ChannelEmailPanel.tsx"), "utf8")).toMatch(/<fieldset className="bc-channel-email-senders">/);
  });

  it("the forms under a channel's tabs stand in from the edge, and the tabs are never squeezed (BUG-284)", () => {
    const css = rules("modules/teams/ChannelPosts.css");
    expect(css(".bc-channel-addtab")).toMatch(/padding:\s*0\.5rem 1\.75rem/);
    expect(css(".bc-channel-tabs")).toMatch(/flex:\s*none/);
    expect(readFileSync(join(__dirname, "modules/files/FileVersions.tsx"), "utf8")).toContain("FilesWorkspace.css");
  });

  it("attendance on a phone is blocks of lines, not a table wider than its dialog (BUG-285)", () => {
    const phone = phoneRules("modules/calendar/CalendarWorkspace.css");
    expect(phone).toMatch(/\.bc-attendance :is\(table, tbody, tr, tbody th\) \{ display: block/);
    expect(phone).toMatch(/\.bc-attendance tbody td::before \{ content: attr\(data-label\)/);
    for (const [cell] of readFileSync(join(__dirname, "modules/calendar/AttendanceDialog.tsx"), "utf8").matchAll(/<td[^>]*>/g)) expect(cell).toContain("data-label");
  });

  it("a message's menu opens from the message's edge under touch, and its importance stands apart from the name (BUG-286)", () => {
    expect(phoneRules("modules/chat/ChatWorkspace.css")).toMatch(/\.bc-chat-actions \.bc-remind \{ position: static/);
    expect(rules("modules/chat/ChatWorkspace.css")(".bc-chat-importance")).toMatch(/margin-inline-start/);
  });

  it("the people of a chat stay inside their panel, and the chat's tabs keep their height over it (BUG-287)", () => {
    const css = rules("modules/chat/ChatWorkspace.css");
    expect(css(".bc-people-panel")).toMatch(oneColumn);
    expect(css(".bc-chat-tabs")).toMatch(/flex:\s*none/);
    expect(phoneRules("modules/chat/ChatWorkspace.css")).toMatch(/\.bc-people-row \{ flex-wrap: wrap/);
  });

  it("names, links and small buttons are big enough for a finger on a phone (BUG-288)", () => {
    expect(phoneRules("presence/presence.css")).toMatch(/\.bc-person-name::after \{[^}]*inset: -0\.35rem 0/);
    expect(phoneRules("modules/chat/ChatWorkspace.css")).toMatch(/\.bc-chat-pinned-link, \.bc-chat-reaction[^{]*\{ min-block-size: 2rem/);
    expect(phoneRules("modules/chat/ChatDetailsPane.css")).toMatch(/\.bc-chat-details-item \{[^}]*min-block-size: 2rem/);
    expect(phoneRules("modules/teams/ChannelPosts.css")).toMatch(/\.bc-post-reply-link[^{]*\{ min-block-size: 2rem/);
    expect(phoneRules("modules/calls/CallsPage.css")).toMatch(/#bc-calls-voicemail"\] \{[^}]*min-block-size: 2rem/);
    expect(phoneRules("modules/admin/AdminPage.css")).toMatch(/\.bc-admin-filters a \{[^}]*min-block-size: 2rem/);
  });

  it("Q&A: emojis stand apart, \"ask anonymously\" has its own line (BUG-289)", () => {
    const css = rules("media/calls.css");
    expect(css('.bc-call-qa-reactions > [role="menu"]')).toMatch(/gap/);
    expect(css(".bc-call-qa .bc-qa-anonymous")).toMatch(/flex:\s*1 1 100%/);
  });

  it("an incoming call never outgrows the screen, and its buttons can be read (BUG-290)", () => {
    const css = rules("media/calls.css");
    expect(css(".bc-call-incoming")).toMatch(/max-block-size:[\s\S]*overflow-y:\s*auto/);
    expect(css(".bc-call-replies")).toMatch(oneColumn);
    for (const selector of [".bc-call-accept", ".bc-call-decline", ".bc-call-replies form button"])
      expect(whiteOn(/background:\s*(#[0-9a-f]{6})/.exec(css(selector))![1]!), selector).toBeGreaterThanOrEqual(4.5);
  });

  it("what a guest must agree to has room before the buttons; the lobby chat's times can be read (BUG-291)", () => {
    expect(rules("modules/guest/GuestMeetPage.css")(".bc-guest .bc-call-consent-text")).toMatch(/margin-block-end/);
    expect(rules("media/calls.css")(".bc-lobby-chat time")).toMatch(/opacity:\s*0\.8/);
  });

  it("a recording's play button is always on the screen; Restore and Copy link look like buttons (BUG-292)", () => {
    const css = rules("modules/recordings/RecordingPage.css");
    expect(css(".bc-recording-controls")).toMatch(/position:\s*sticky/);
    expect(css(".bc-recording > button")).toMatch(/justify-self:\s*start/);
    expect(css(".bc-recording header p")).toBe("");
  });

  it("admin lists and forms are no wider than a phone (BUG-293)", () => {
    const css = rules("modules/admin/AdminPage.css");
    for (const selector of [".bc-admin-list", ".bc-admin-form", ".bc-admin-form label", ".bc-admin-reports li ul"]) expect(css(selector), selector).toMatch(oneColumn);
    expect(css(".bc-admin-list li")).toMatch(/overflow-wrap:\s*anywhere/);
    expect(phoneRules("modules/admin/AdminPage.css")).toMatch(/\.bc-admin-template-options tr \{ display: grid/);
  });

  it("admin fields stand apart from their names, a theme shows its colour, the team list's buttons stay in sight (BUG-294)", () => {
    const css = rules("modules/admin/AdminPage.css");
    expect(css(".bc-admin-section > label:not(.bc-trend-choice), .bc-admin-actions label")).toMatch(/gap/);
    expect(css(".bc-admin-theme-swatch")).toMatch(/inline-size:\s*1\.5rem/);
    expect(css(".bc-admin-table caption")).toMatch(/padding-block/);
    expect(css(".bc-admin-table-scroll tr > :is(th, td):last-child:not([colspan])")).toMatch(/position:\s*sticky/);
  });

  it("unread chats stand out in the list, and the whole emoji picker leaves room for Send (BUG-313, BUG-314)", () => {
    const css = rules("modules/chat/ChatWorkspace.css");
    const weight = (selector: string) => Number(/font-weight:\s*(\d+)/.exec(css(selector))![1]);
    expect(weight(".bc-chat-conversation.is-unread strong") - weight(".bc-chat-conversation strong")).toBeGreaterThanOrEqual(200);
    expect(css(".bc-chat-unread-mark")).toMatch(/background:\s*var\(--bc-primary\)/);
    expect(rules("modules/chat/ChatComposer.css")(".bc-composer .bc-emoji-grid")).toMatch(/max-block-size:\s*clamp\(5rem, 100vh/);
  });
});
