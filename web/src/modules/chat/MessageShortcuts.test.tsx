import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ChatMessageItem } from "./ChatMessageItem";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }), initReactI18next: { type: "3rdParty", init: () => undefined } }));
afterEach(cleanup);

const message = (id: string, own: boolean) => ({ id, author: own ? "Me" : "Ann", text: `text ${id}`, files: [], own });

describe("single-key message shortcuts (T-327)", () => {
  it("replies, saves, forwards and deletes the focused message, and moves between messages with the arrows", () => {
    const actions = { onReply: vi.fn(), onSave: vi.fn(), onStartForward: vi.fn(), onDelete: vi.fn(), onEdit: vi.fn() };
    const { container } = render(<div>{[message("a", false), message("b", true)].map((m) => <ChatMessageItem key={m.id} message={m} actions={actions} />)}</div>);
    const [first, second] = [...container.querySelectorAll<HTMLElement>(".bc-chat-message")] as [HTMLElement, HTMLElement];
    first.focus();
    fireEvent.keyDown(first, { key: "r" });
    expect(actions.onReply).toHaveBeenCalledWith("a");
    fireEvent.keyDown(first, { key: "S" });
    expect(actions.onSave).toHaveBeenCalledWith("a");
    fireEvent.keyDown(first, { key: "f" });
    expect(actions.onStartForward).toHaveBeenCalledWith("a");
    // Someone else's message cannot be deleted or edited.
    fireEvent.keyDown(first, { key: "Delete" });
    fireEvent.keyDown(first, { key: "e" });
    expect(actions.onDelete).not.toHaveBeenCalled();
    expect(screen.queryByRole("button", { name: "chat.save" })).toBeNull();
    fireEvent.keyDown(first, { key: "ArrowDown" });
    expect(document.activeElement).toBe(second);
    fireEvent.keyDown(second, { key: "Delete" });
    expect(actions.onDelete).toHaveBeenCalledWith("b");
    fireEvent.keyDown(second, { key: "e" });
    expect(screen.getByRole("button", { name: "chat.save" })).toBeTruthy();
  });

  it("ignores keys typed in the message's own controls and with modifiers", () => {
    const actions = { onReply: vi.fn() };
    const { container } = render(<ChatMessageItem message={message("a", false)} actions={actions} />);
    fireEvent.keyDown(screen.getByRole("button", { name: "chat.reply" }), { key: "r" });
    fireEvent.keyDown(container.querySelector(".bc-chat-message")!, { key: "r", ctrlKey: true });
    expect(actions.onReply).not.toHaveBeenCalled();
  });

  it("uses the keys I chose in Settings, and none for an action I turned off (T-536)", async () => {
    const { useSession } = await import("../../store/session");
    const before = useSession.getState().settings;
    useSession.setState({ settings: { ...(before ?? {}), messageShortcuts: { reply: "q", forward: "" } } as never });
    try {
      const actions = { onReply: vi.fn(), onStartForward: vi.fn(), onSave: vi.fn() };
      const { container } = render(<ChatMessageItem message={message("a", false)} actions={actions} />);
      const item = container.querySelector<HTMLElement>(".bc-chat-message")!;
      fireEvent.keyDown(item, { key: "r" });
      fireEvent.keyDown(item, { key: "f" });
      expect(actions.onReply).not.toHaveBeenCalled();
      expect(actions.onStartForward).not.toHaveBeenCalled();
      fireEvent.keyDown(item, { key: "q" });
      fireEvent.keyDown(item, { key: "s" });
      expect(actions.onReply).toHaveBeenCalledWith("a");
      expect(actions.onSave).toHaveBeenCalledWith("a");
      expect(item.getAttribute("aria-keyshortcuts")).toBe("Q E Delete S ArrowUp ArrowDown");
    } finally {
      useSession.setState({ settings: before });
    }
  });
});
