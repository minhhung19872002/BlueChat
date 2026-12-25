import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import TeamsPage from "./TeamsPage";

const team = { id: "t1", name: "Launch", archived: false, myRole: 0, sharedOnly: false, imageKey: null, settings: {},
  channels: [{ id: "c1", name: "Partners", isGeneral: false, type: 2, hidden: false, pinnedOrder: null, myChannelRole: 1, hostTeamId: null, layout: 0 }] };
const message = (id: string, senderId: string, text: string) => ({ id, conversationId: "p1", sequence: id === "m1" ? 1 : 2, senderId, bodyText: text, bodyHtml: null,
  sentAt: "2026-12-13T05:00:00Z", editedAt: null, isDeleted: false, reactions: [], attachments: [], mentions: [], kind: 0 });
vi.mock("../../api/client", () => ({
  api: new Proxy({}, { get: (_target, name: string) => () => {
    if (name === "teams") return Promise.resolve([team]);
    if (name === "teamMembers") return Promise.resolve([{ userId: "me", displayName: "Me", email: null, role: 0 }]);
    if (name === "channelMembers") return Promise.resolve([{ userId: "me", displayName: "Me", email: null, role: 0 },
      { userId: "zoe", displayName: "Zoe", email: null, role: 1, external: true }]);
    if (name === "channelPosts") return Promise.resolve([{ postId: "p1", subject: null, post: message("m1", "zoe", "Hello from South"), replyCount: 0,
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

describe("a shared channel's posts (T-329)", () => {
  it("names a person of another organisation from the channel's people and marks them external", async () => {
    window.history.replaceState(null, "", "/teams?team=t1&channel=c1");
    render(<QueryClientProvider client={new QueryClient()}><TeamsPage /></QueryClientProvider>);
    // The whole Teams page renders here: under a full parallel run it can take longer than findBy's default second.
    expect(await screen.findByText("Hello from South", undefined, { timeout: 20_000 })).toBeTruthy();
    expect(await screen.findByText("Zoe", undefined, { timeout: 20_000 })).toBeTruthy();
    expect(screen.getByText("trust.external")).toBeTruthy();
  }, 45_000);
});
