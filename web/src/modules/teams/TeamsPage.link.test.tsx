import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import TeamsPage from "./TeamsPage";

const board = { id: "t9", name: "Board", description: null, visibility: 0, member: false, requested: false };
const joined = { id: "t9", name: "Board", archived: false, myRole: 2, sharedOnly: false, imageKey: null, settings: {},
  channels: [{ id: "c9", name: "General", isGeneral: true, type: 0, hidden: false, pinnedOrder: null, myChannelRole: null, hostTeamId: null, layout: 0 }] };
const { state } = vi.hoisted(() => ({ state: { inTeam: false, joins: 0 } }));
vi.mock("../../api/client", () => ({
  api: new Proxy({}, { get: (_target, name: string) => () => {
    if (name === "teams") return Promise.resolve(state.inTeam ? [joined] : []);
    if (name === "teamLink") return Promise.resolve(board);
    if (name === "joinTeamWithLink") { state.joins++; state.inTeam = true; return Promise.resolve({ team: joined, requestedTeamId: null, requestedTeamName: null }); }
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

describe("a link to a team the person is not in (T-056)", () => {
  it("offers to join a public team and then opens it", async () => {
    window.history.replaceState(null, "", "/teams?team=t9");
    render(<QueryClientProvider client={new QueryClient()}><TeamsPage /></QueryClientProvider>);
    expect(await screen.findByText("teams.linkPublic")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "teams.linkJoin" }));
    await waitFor(() => expect(state.joins).toBe(1));
    await waitFor(() => expect(screen.queryByText("teams.linkPublic")).toBeNull());
    expect((await screen.findAllByText("General")).length).toBeGreaterThan(0);
  });
});

describe("the address of the open channel", () => {
  it("keeps the team and channel in the address, so reloading the page stays on the channel", async () => {
    state.inTeam = true;
    window.history.replaceState(null, "", "/teams?team=t9&channel=c9");
    render(<QueryClientProvider client={new QueryClient()}><TeamsPage /></QueryClientProvider>);
    expect((await screen.findAllByText("General")).length).toBeGreaterThan(0);
    await waitFor(() => expect(window.location.search).toBe("?team=t9&channel=c9"));
  });
});
