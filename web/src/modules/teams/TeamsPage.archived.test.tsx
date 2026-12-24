import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import TeamsPage from "./TeamsPage";

const state = vi.hoisted(() => ({ archived: false, sender: "zoe" }));
const team = { id: "t1", name: "Launch", myRole: 0, sharedOnly: false, imageKey: null, settings: { membersCanEditMessages: true, membersCanDeleteMessages: true },
  channels: [{ id: "c1", name: "Partners", isGeneral: false, type: 2, hidden: false, pinnedOrder: null, myChannelRole: 1, hostTeamId: null, layout: 0 }] };
const message = (id: string, senderId: string, text: string) => ({ id, conversationId: "p1", sequence: id === "m1" ? 1 : 2, senderId, bodyText: text, bodyHtml: null,
  sentAt: "2026-12-13T05:00:00Z", editedAt: null, isDeleted: false, reactions: [], attachments: [], mentions: [], kind: 0 });
vi.mock("../../api/client", () => ({
  api: new Proxy({}, { get: (_target, name: string) => () => {
    if (name === "teams") return Promise.resolve([{ ...team, archived: state.archived }]);
    if (name === "teamMembers") return Promise.resolve([{ userId: "me", displayName: "Me", email: null, role: 0 }]);
    if (name === "channelMembers") return Promise.resolve([{ userId: "me", displayName: "Me", email: null, role: 0 },
      { userId: "zoe", displayName: "Zoe", email: null, role: 1, external: true }]);
    if (name === "channelPosts") return Promise.resolve([{ postId: "p1", subject: null, post: message("m1", state.sender, "Hello from South"), replyCount: 0,
      lastActivityAt: "", replies: [] }]);
    return Promise.resolve([]);
  } }),
}));
vi.mock("../../api/activityBadge", () => ({ markChannelActivityRead: () => Promise.resolve() }));
vi.mock("../../realtime/gateway", () => ({ onEvent: () => () => undefined }));
vi.mock("../../media/CallProvider", () => ({ useCalls: () => ({ inCall: false, prepare: vi.fn() }) }));
vi.mock("../../store/session", () => ({ useSession: (pick: (state: unknown) => unknown) => pick({ me: { userId: "me", isGuest: false, blockedApps: [] } }) }));
vi.mock("./RichEditor", () => import("../chat/richEditorStub"));
vi.mock("../chat/RichEditor", () => import("../chat/richEditorStub"));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(() => { cleanup(); window.history.replaceState(null, "", "/"); });

describe("an archived team's posts (BUG-211)", () => {
  it.each([[false, true], [true, false]])("archived %s: one's own post can be changed and reacted to: %s", async (archived, offered) => {
    state.archived = archived;
    state.sender = "me";
    window.history.replaceState(null, "", "/teams?team=t1&channel=c1");
    render(<QueryClientProvider client={new QueryClient()}><TeamsPage /></QueryClientProvider>);
    expect(await screen.findByText("Hello from South", undefined, { timeout: 5000 })).toBeTruthy();
    for (const name of ["posts.like", "posts.edit", "posts.delete"]) await waitFor(() => expect(Boolean(screen.queryByRole("button", { name })), name).toBe(offered));
    // Reading, and copying what is there, stays.
    expect(screen.getByRole("button", { name: "chat.copyLink" })).toBeTruthy();
  });
});
