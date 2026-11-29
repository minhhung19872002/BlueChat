import { cleanup, render, screen } from "@testing-library/react";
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
  id: "m1", conversationId: "c1", sequence: 3, senderId: "me", clientMessageId: "x", kind: 0, bodyHtml: "", bodyText: "",
  importance: 0, event: null, sentAt: "2026-11-29T00:00:00Z",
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
});
