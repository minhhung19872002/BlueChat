import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ActivityWorkspace, type ActivityItem } from "./ActivityWorkspace";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(cleanup);

describe("activity workspace", () => {
  const items: ActivityItem[] = [
    { id: "one", kind: "mention", title: "Mention", description: "A mention", occurredAt: "2026-11-27T08:00:00Z", read: false },
    { id: "two", kind: "meeting", title: "Meeting", description: "A meeting", occurredAt: "2026-11-27T09:00:00Z", read: true },
  ];

  it("filters with Ctrl+Alt+U, C and M, marks all read with Ctrl+Alt+K, and Ctrl+Shift+F goes to the filter (T-421)", () => {
    const onMarkAllRead = vi.fn();
    const feed: ActivityItem[] = [...items, { id: "three", kind: "call", title: "Missed call", description: "From Ana", occurredAt: "2026-11-27T10:00:00Z", read: true }];
    render(<ActivityWorkspace items={feed} selectedId={null} onMarkAllRead={onMarkAllRead} />);
    const filter = screen.getByRole("combobox") as HTMLSelectElement;
    const titles = () => screen.getAllByRole("listitem").map((li) => li.textContent ?? "");
    fireEvent.keyDown(window, { code: "KeyC", ctrlKey: true, altKey: true });
    expect(filter.value).toBe("call");
    expect(titles().every((title) => title.includes("Missed call"))).toBe(true);
    fireEvent.keyDown(window, { code: "KeyM", ctrlKey: true, altKey: true });
    expect(filter.value).toBe("mention");
    fireEvent.keyDown(window, { code: "KeyU", ctrlKey: true, altKey: true });
    expect(filter.value).toBe("unread");
    fireEvent.keyDown(window, { code: "KeyK", ctrlKey: true, altKey: true });
    expect(onMarkAllRead).toHaveBeenCalledTimes(1);
    fireEvent.keyDown(window, { code: "KeyF", ctrlKey: true, shiftKey: true });
    expect(document.activeElement).toBe(filter);
  });

  it("opens the notification settings from the feed (T-580)", () => {
    const onSettings = vi.fn();
    render(<ActivityWorkspace items={items} selectedId={null} onSettings={onSettings} />);
    fireEvent.click(screen.getByRole("button", { name: "activity.notificationSettings" }));
    expect(onSettings).toHaveBeenCalledTimes(1);
  });

  it("says what will be here and offers a chat while there is nothing yet, but not before it is known (T-995)", () => {
    const onStartChat = vi.fn();
    const { rerender } = render(<ActivityWorkspace items={[]} selectedId={null} loading onStartChat={onStartChat} />);
    expect(screen.queryByText("firstUse.activity")).toBeNull();
    rerender(<ActivityWorkspace items={[]} selectedId={null} onStartChat={onStartChat} />);
    expect(screen.getByText("firstUse.activity")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "people.newChat" }));
    expect(onStartChat).toHaveBeenCalled();
    rerender(<ActivityWorkspace items={[]} selectedId={null} />); // someone who may not chat
    expect(screen.queryByRole("button", { name: "people.newChat" })).toBeNull();
  });

  it("shows an unavailable state without claiming the feed is empty", () => {
    render(<ActivityWorkspace items={[]} selectedId={null} unavailable />);
    expect(screen.getByRole("heading", { name: "activity.unavailableTitle" })).toBeTruthy();
    expect(screen.queryByRole("combobox")).toBeNull();
  });

  it("finds items by words in their title or text, ignoring case and accents", () => {
    render(<ActivityWorkspace items={[...items, { id: "three", kind: "reply", title: "Lan trả lời", description: "Kế hoạch quý một", occurredAt: "2026-11-27T10:00:00Z", read: true }]}
      selectedId={null} />);
    fireEvent.change(screen.getByRole("searchbox", { name: "activity.search" }), { target: { value: "KE HOACH" } });
    expect(screen.getByText("Lan trả lời")).toBeTruthy();
    expect(screen.queryByText("Mention")).toBeNull();
    fireEvent.change(screen.getByRole("searchbox", { name: "activity.search" }), { target: { value: "nothing like it" } });
    expect(screen.getByText("activity.noResults")).toBeTruthy();
  });

  it("keeps tag mentions under mentions and has a filter of their own (T-091)", () => {
    render(<ActivityWorkspace items={[...items, { id: "tag", kind: "tagMention", title: "Tagged", description: "@Leads", occurredAt: "2026-11-27T10:00:00Z", read: true }]}
      selectedId={null} />);
    const filter = screen.getByRole("combobox", { name: "activity.filter" });
    fireEvent.change(filter, { target: { value: "mention" } });
    expect(screen.getByRole("button", { name: /Tagged/ })).toBeTruthy();
    expect(screen.getByRole("button", { name: /^Mention/ })).toBeTruthy();
    fireEvent.change(filter, { target: { value: "tagMention" } });
    expect(screen.getByRole("button", { name: /Tagged/ })).toBeTruthy();
    expect(screen.queryByRole("button", { name: /^Mention/ })).toBeNull();
  });

  it("shows who did it with the kind of activity, a dot while unread, and no line that repeats the title (T-951)", () => {
    const { container } = render(<ActivityWorkspace selectedId={null} items={[
      { id: "a", kind: "meeting", title: "Ann Lee invited you: Planning", description: "Planning", occurredAt: "2026-11-27T08:00:00Z", read: false, actor: { userId: "u1", name: "Ann Lee" } },
      { id: "b", kind: "call", title: "Missed call", description: "Kho", occurredAt: "2026-11-27T07:00:00Z", read: true }]} />);
    const [first, second] = [...container.querySelectorAll(".bc-activity-items li")];
    expect(first!.querySelector(".bc-activity-icon")!.textContent).toBe("AL");
    expect(first!.querySelector(".bc-activity-kind .anticon-calendar")).toBeTruthy();
    expect(first!.querySelector(".bc-activity-unread")!.textContent).toBe("activity.unread");
    expect(first!.querySelectorAll(".bc-activity-copy > span")).toHaveLength(0);
    expect(second!.querySelector(".bc-activity-icon .anticon-phone")).toBeTruthy();
    expect(second!.querySelector(".bc-activity-unread")).toBeNull();
    expect(second!.querySelector(".bc-activity-copy > span")!.textContent).toBe("Kho");
  });

  it("filters unread items and invokes the supplied read actions", () => {
    const onSelect = vi.fn();
    const onMarkRead = vi.fn();
    const onMarkAllRead = vi.fn();
    render(<ActivityWorkspace items={items} selectedId="one" onSelect={onSelect} onMarkRead={onMarkRead} onMarkAllRead={onMarkAllRead} />);
    fireEvent.change(screen.getByRole("combobox", { name: "activity.filter" }), { target: { value: "unread" } });
    expect(screen.queryByRole("button", { name: /Meeting/ })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: /Mention/ }));
    fireEvent.click(screen.getByRole("button", { name: "activity.markRead" }));
    fireEvent.click(screen.getByRole("button", { name: "activity.markAllRead" }));
    expect(onSelect).toHaveBeenCalledWith("one");
    expect(onMarkRead).toHaveBeenCalledWith("one");
    expect(onMarkAllRead).toHaveBeenCalledOnce();
  });
});
