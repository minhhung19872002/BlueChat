import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import TeamsPage from "./TeamsPage";

const owned = { id: "t1", name: "Mine", archived: false, myRole: 0, sharedOnly: false, imageKey: null,
  settings: { membersCanCreateUpdateChannels: true, membersCanDeleteRestoreChannels: true, membersCanCreatePrivateChannels: true },
  channels: [{ id: "c1", name: "General", isGeneral: true, type: 0, hidden: false, pinnedOrder: null, myChannelRole: null, hostTeamId: null, layout: 0 }] };
const { me, teams } = vi.hoisted(() => ({ me: { current: {} as Record<string, unknown> }, teams: { current: [] as unknown[] } }));
vi.mock("../../api/client", () => ({
  api: new Proxy({}, { get: (_target, name: string) => () => Promise.resolve(name === "teams" ? teams.current : []) }),
}));
vi.mock("../../api/activityBadge", () => ({ markChannelActivityRead: () => Promise.resolve() }));
vi.mock("../../realtime/gateway", () => ({ onEvent: () => () => undefined }));
vi.mock("../../media/CallProvider", () => ({ useCalls: () => ({ inCall: false, prepare: vi.fn() }) }));
vi.mock("../../store/session", () => ({ useSession: (pick: (state: unknown) => unknown) => pick({ me: me.current }) }));
vi.mock("./RichEditor", () => import("../chat/richEditorStub"));
vi.mock("../chat/RichEditor", () => import("../chat/richEditorStub"));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(() => cleanup());

async function openNewChannel() {
  teams.current = [owned];
  render(<QueryClientProvider client={new QueryClient()}><TeamsPage /></QueryClientProvider>);
  fireEvent.click(await screen.findByRole("button", { name: "teams.addChannelTo" }));
  await screen.findByRole("textbox", { name: "teams.description" });
}

describe("the teams policy (BUG-146)", () => {
  it("offers creating teams and private and shared channels when it allows them", async () => {
    me.current = { userId: "me", isGuest: false, blockedApps: [] };
    await openNewChannel();
    expect(screen.getByRole("button", { name: "teams.create" })).toBeTruthy();
    expect(screen.getByRole("radio", { name: /teams.privateChannel/ })).toBeTruthy();
    expect(screen.getByRole("radio", { name: /teams.sharedChannel/ })).toBeTruthy();
  });

  it("offers none of them when it turns them off", async () => {
    me.current = { userId: "me", isGuest: false, blockedApps: [], createTeams: false, privateChannels: false, sharedChannels: false };
    await openNewChannel();
    expect(screen.queryByRole("button", { name: "teams.create" })).toBeNull();
    expect(screen.queryByRole("radio", { name: /teams.privateChannel/ })).toBeNull();
    expect(screen.queryByRole("radio", { name: /teams.sharedChannel/ })).toBeNull();
  });
});

describe("no teams yet (T-995)", () => {
  const steps = async (who: Record<string, unknown>, text: string) => {
    me.current = { userId: "me", blockedApps: [], ...who };
    teams.current = [];
    render(<QueryClientProvider client={new QueryClient()}><TeamsPage /></QueryClientProvider>);
    const card = (await screen.findByText(text)).parentElement!;
    return within(card).queryAllByRole("button").map((button) => button.textContent);
  };
  it("offers creating and joining as the person may", async () => {
    expect(await steps({ isGuest: false }, "firstUse.teams")).toEqual(["teams.create", "teams.join"]);
    cleanup();
    expect(await steps({ isGuest: false, createTeams: false }, "firstUse.teamsJoin")).toEqual(["teams.join"]);
    cleanup();
    expect(await steps({ isGuest: true }, "firstUse.teamsGuest")).toEqual([]);
  });
});

describe("a guest's channels (T-060, BUG-147)", () => {
  const asGuest = (settings: Record<string, boolean>) => ({ ...owned, myRole: 2, settings: { ...owned.settings, ...settings } });
  it("offers a guest a new channel only when the owners allow guests to create channels", async () => {
    me.current = { userId: "me", isGuest: true, blockedApps: [] };
    teams.current = [asGuest({ guestsCanCreateUpdateChannels: false })];
    const first = render(<QueryClientProvider client={new QueryClient()}><TeamsPage /></QueryClientProvider>);
    expect((await screen.findAllByText("Mine")).length).toBeGreaterThan(0);
    expect(screen.queryByRole("button", { name: "teams.addChannelTo" })).toBeNull();
    first.unmount();
    teams.current = [asGuest({ guestsCanCreateUpdateChannels: true })];
    render(<QueryClientProvider client={new QueryClient()}><TeamsPage /></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("button", { name: "teams.addChannelTo" }));
    await screen.findByRole("textbox", { name: "teams.description" });
    expect(screen.queryByRole("radio", { name: /teams.privateChannel/ })).toBeNull();
  });
});
