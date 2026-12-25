import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ScheduledList, toLocalInput } from "./ScheduledList";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));

const future = new Date(Date.now() + 3_600_000);
const items = [
  { id: "s1", text: "later", when: "soon", sendAt: future.toISOString(), failed: false },
  { id: "s2", text: "broken", when: "then", sendAt: "2020-01-01T10:00:00Z", failed: true, reason: "You left the chat." },
];

describe("ScheduledList", () => {
  afterEach(cleanup);
  it("formats a time for the local date-time field", () => {
    const local = toLocalInput(future.toISOString());
    expect(new Date(local).getTime()).toBe(Math.floor(future.getTime() / 60_000) * 60_000);
  });

  it("changes the text and the time of a pending message", async () => {
    const onUpdate = vi.fn().mockResolvedValue(undefined);
    render(<ScheduledList items={items} onUpdate={onUpdate} onCancel={vi.fn()} />);
    // A message that failed is scheduled again (below).
    expect(screen.getAllByRole("button", { name: "chat.editScheduled" })).toHaveLength(1);
    fireEvent.click(screen.getByRole("button", { name: "chat.editScheduled" }));
    fireEvent.change(screen.getByRole("textbox", { name: "chat.scheduledText" }), { target: { value: " sooner " } });
    const at = new Date(Date.now() + 7_200_000);
    fireEvent.change(screen.getByLabelText("composer.sendAt"), { target: { value: toLocalInput(at.toISOString()) } });
    fireEvent.click(screen.getByRole("button", { name: "chat.save" }));
    await vi.waitFor(() => expect(onUpdate).toHaveBeenCalledTimes(1));
    expect(onUpdate.mock.calls[0]![0]).toBe("s1");
    expect(onUpdate.mock.calls[0]![1]).toBe("sooner");
    await vi.waitFor(() => expect(screen.queryByRole("textbox", { name: "chat.scheduledText" })).toBeNull());
  });

  it("says why a message was not sent, sends it at another time or deletes it (BUG-241)", async () => {
    const onUpdate = vi.fn().mockResolvedValue(undefined), onCancel = vi.fn();
    render(<ScheduledList items={items} onUpdate={onUpdate} onCancel={onCancel} />);
    expect(screen.getByText("You left the chat.")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "chat.deleteScheduled" }));
    expect(onCancel).toHaveBeenCalledWith("s2");
    fireEvent.click(screen.getByRole("button", { name: "chat.scheduleAgain" }));
    fireEvent.click(screen.getByRole("button", { name: "chat.save" }));
    await vi.waitFor(() => expect(onUpdate).toHaveBeenCalledTimes(1));
    expect(onUpdate.mock.calls[0]!.slice(0, 2)).toEqual(["s2", "broken"]);
    expect((onUpdate.mock.calls[0]![2] as Date).getTime()).toBeGreaterThan(Date.now());
  });

  it("refuses a time in the past", () => {
    const onUpdate = vi.fn();
    render(<ScheduledList items={items} onUpdate={onUpdate} />);
    fireEvent.click(screen.getByRole("button", { name: "chat.editScheduled" }));
    fireEvent.change(screen.getByLabelText("composer.sendAt"), { target: { value: "2020-01-01T10:00" } });
    fireEvent.click(screen.getByRole("button", { name: "chat.save" }));
    expect(screen.getByRole("alert").textContent).toBe("chat.scheduledInvalid");
    expect(onUpdate).not.toHaveBeenCalled();
  });

  it("keeps line breaks and the exact time when only the text changes", async () => {
    const onUpdate = vi.fn().mockResolvedValue(undefined);
    const exact = new Date(Math.floor(Date.now() / 60_000) * 60_000 + 3_600_000 + 42_000).toISOString();
    render(<ScheduledList items={[{ ...items[0]!, sendAt: exact }]} onUpdate={onUpdate} />);
    fireEvent.click(screen.getByRole("button", { name: "chat.editScheduled" }));
    fireEvent.change(screen.getByRole("textbox", { name: "chat.scheduledText" }), { target: { value: "line1\nline2" } });
    fireEvent.click(screen.getByRole("button", { name: "chat.save" }));
    await vi.waitFor(() => expect(onUpdate).toHaveBeenCalled());
    expect(onUpdate.mock.calls[0]![1]).toBe("line1\nline2");
    expect((onUpdate.mock.calls[0]![2] as Date).toISOString()).toBe(exact);
  });
});
