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
