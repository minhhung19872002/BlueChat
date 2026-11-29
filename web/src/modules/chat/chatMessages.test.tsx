import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { TFunction } from "i18next";
import type { ChatMessage } from "../../api/types";
import { toMessageView } from "./ChatPage";
import { ChatWorkspace } from "./ChatWorkspace";

vi.mock("../../api/client", () => ({ api: {} }));
vi.mock("../../realtime/gateway", () => ({ onEvent: () => () => undefined }));
vi.mock("../../store/session", () => ({ useSession: () => undefined }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(cleanup);

const t = ((key: string, values?: Record<string, string>) => `${key} ${JSON.stringify(values ?? {})}`) as unknown as TFunction;
const base: ChatMessage = {
  id: "m1", conversationId: "c1", sequence: 3, changeSequence: 3, senderId: "me", clientMessageId: "x", kind: 0, bodyHtml: "",
  bodyText: "", importance: 0, event: null, reactions: [], sentAt: "2026-11-29T00:00:00Z", editedAt: null, isDeleted: false,
};

describe("chat messages", () => {
  it("renders a system message from its event in the reader's language, naming the reader as you", () => {
    const view = toMessageView({ ...base, kind: 1, event: { type: "members.added", actorId: "me", userIds: ["u2", "u3"], title: null } }, "me", t);
    expect(view.system).toBe(true);
    expect(view.text).toBe('chat.system.membersAdded {"actor":"chat.you {}","people":"u2, u3","title":""}');
  });

  it("keeps an ordinary message as authored text", () => {
    const view = toMessageView({ ...base, senderId: "u2", bodyText: "hello" }, "me", t);
    expect(view.system).toBeUndefined();
    expect(view).toMatchObject({ author: "u2", text: "hello", own: false });
  });

  it("shows a notice instead of the composer in a chat the user has left", () => {
    render(<ChatWorkspace conversations={[{ id: "c1", title: "Group", readOnlyNotice: "chat.left" }]} selectedId="c1"
      messages={[{ id: "n1", author: "", text: "notice", files: [], own: false, system: true }]} onSend={() => undefined} />);
    expect(screen.getByRole("status").textContent).toBe("chat.left");
    expect(screen.getByText("notice").className).toBe("bc-chat-notice");
    expect(screen.queryByRole("button", { name: "composer.send" })).toBeNull();
  });

  it("maps edits, deletion and reactions, marking the reader's own reaction", () => {
    const view = toMessageView({ ...base, editedAt: "2026-11-29T01:00:00Z", reactions: [{ emoji: "👍", userIds: ["u2", "me"] }] }, "me", t);
    expect(view).toMatchObject({ edited: true, deleted: false, reactions: [{ emoji: "👍", count: 2, mine: true }] });
  });

  it("edits inline, deletes and undoes own messages, and toggles reactions", async () => {
    const onEdit = vi.fn(); const onDelete = vi.fn(); const onRestore = vi.fn(); const onReact = vi.fn();
    const messages = [
      { id: "own", author: "you", text: "draft", files: [], own: true, edited: true, reactions: [{ emoji: "👍", count: 1, mine: true }] },
      { id: "gone", author: "you", text: "", files: [], own: true, deleted: true },
      { id: "theirs", author: "u2", text: "hi", files: [], own: false },
    ];
    render(<ChatWorkspace conversations={[{ id: "c1", title: "Chat" }]} selectedId="c1" messages={messages}
      onEdit={onEdit} onDelete={onDelete} onRestore={onRestore} onReact={onReact} />);
    expect(screen.getByText("chat.edited")).toBeTruthy();
    expect(screen.getAllByRole("button", { name: "chat.edit" })).toHaveLength(1);

    fireEvent.click(screen.getByRole("button", { name: "chat.edit" }));
    fireEvent.change(screen.getByRole("textbox", { name: "chat.editLabel" }), { target: { value: "final" } });
    fireEvent.click(screen.getByRole("button", { name: "chat.save" }));
    expect(onEdit).toHaveBeenCalledWith("own", "final");

    fireEvent.click(await screen.findByRole("button", { name: "chat.delete" }));
    expect(onDelete).toHaveBeenCalledWith("own");
    expect(screen.getByText("chat.deleted")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "chat.undo" }));
    expect(onRestore).toHaveBeenCalledWith("gone");

    fireEvent.click(screen.getByRole("button", { name: "chat.reactionLabel", pressed: true }));
    expect(onReact).toHaveBeenCalledWith("own", "👍", false);
    fireEvent.click(screen.getAllByRole("button", { name: "chat.addReaction" })[1]!);
    fireEvent.click(screen.getAllByRole("button", { name: "chat.reactWith" })[0]!);
    expect(onReact).toHaveBeenLastCalledWith("theirs", "👍", true);
  });

  it("offers no message actions in a chat the user has left", () => {
    render(<ChatWorkspace conversations={[{ id: "c1", title: "Group", readOnlyNotice: "chat.left" }]} selectedId="c1"
      messages={[{ id: "own", author: "you", text: "old", files: [], own: true }]} onEdit={vi.fn()} onDelete={vi.fn()} onReact={vi.fn()} />);
    expect(screen.queryByRole("button", { name: "chat.edit" })).toBeNull();
    expect(screen.queryByRole("button", { name: "chat.addReaction" })).toBeNull();
  });
});
