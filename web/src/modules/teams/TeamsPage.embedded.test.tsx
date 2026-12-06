import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import TeamsPage from "./TeamsPage";

const teams = [{
  id: "t1", name: "Design", archived: false, myRole: 1, sharedOnly: false, imageKey: null, settings: {},
  channels: [{ id: "c1", name: "Reviews", isGeneral: false, type: 0, hidden: false, pinnedOrder: null, myChannelRole: null, hostTeamId: null, layout: 0 }],
}];
// Every other call answers with nothing: the test is about what the embedded page shows.
vi.mock("../../api/client", () => ({
  api: new Proxy({}, { get: (_target, name) => name === "teams" ? () => Promise.resolve(teams) : () => Promise.resolve([]) }),
}));
vi.mock("../../api/activityBadge", () => ({ markChannelActivityRead: () => Promise.resolve() }));
vi.mock("../../realtime/gateway", () => ({ onEvent: () => () => undefined }));
vi.mock("../../media/CallProvider", () => ({ useCalls: () => ({ inCall: false, prepare: vi.fn() }) }));
vi.mock("../../store/session", () => ({ useSession: (pick: (state: unknown) => unknown) => pick({ me: { userId: "me", isGuest: false, blockedApps: [] } }) }));
vi.mock("./RichEditor", () => import("../chat/richEditorStub"));
vi.mock("../chat/RichEditor", () => import("../chat/richEditorStub"));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(cleanup);

describe("a channel opened in the chat pane (T-015)", () => {
  it("shows the channel with its tabs and no team list", async () => {
    render(<QueryClientProvider client={new QueryClient()}><TeamsPage embedded={{ teamId: "t1", channelId: "c1" }} /></QueryClientProvider>);
    expect((await screen.findByRole("heading", { level: 2 })).textContent).toBe("# Reviews Design");
    expect(screen.getByRole("tablist", { name: "posts.tabs" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "teams.create" })).toBeNull();
  });
});
