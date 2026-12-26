import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import TeamsPage from "./TeamsPage";

const teams = [{
  id: "t1", name: "Design", archived: false, myRole: 1, sharedOnly: false, imageKey: null, settings: {},
  channels: [{ id: "c1", name: "Reviews", isGeneral: false, type: 0, hidden: false, pinnedOrder: null, myChannelRole: null, hostTeamId: null, layout: 0 }],
}];
const inTab = [{ fileId: "f1", name: "Plan.txt", size: 3, contentType: "text/plain", inline: false, messageId: null, sequence: null,
  sentBy: "ann", sentAt: "2026-12-07T08:00:00Z" }];
const { calls } = vi.hoisted(() => ({ calls: [] as [string, unknown[]][] }));
// Every call is recorded; the ones the Files tab needs answer with data, the rest with nothing.
vi.mock("../../api/client", () => ({
  api: new Proxy({}, { get: (_target, name: string) => (...args: unknown[]) => {
    calls.push([name, args]);
    return Promise.resolve(name === "teams" ? teams : name === "channelFiles" ? inTab : []);
  } }),
}));
vi.mock("../../api/tus", () => ({ uploadFile: () => Promise.resolve("up1"), fileObjectUrl: vi.fn() }));
vi.mock("../../api/activityBadge", () => ({ markChannelActivityRead: () => Promise.resolve() }));
vi.mock("../../realtime/gateway", () => ({ onEvent: () => () => undefined }));
vi.mock("../../media/CallProvider", () => ({ useCalls: () => ({ inCall: false, prepare: vi.fn() }) }));
vi.mock("../../store/session", () => ({ useSession: (pick: (state: unknown) => unknown) => pick({ me: { userId: "me", isGuest: false, blockedApps: [] } }) }));
vi.mock("./RichEditor", () => import("../chat/richEditorStub"));
vi.mock("../chat/RichEditor", () => import("../chat/richEditorStub"));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(() => { cleanup(); calls.length = 0; vi.restoreAllMocks(); });

async function upload(name: string) {
  render(<QueryClientProvider client={new QueryClient()}><TeamsPage embedded={{ teamId: "t1", channelId: "c1" }} /></QueryClientProvider>);
  fireEvent.click(await screen.findByRole("tab", { name: "posts.tabFiles" }));
  await screen.findByText("Plan.txt");
  const input = document.querySelector<HTMLInputElement>(".bc-files-upload input[type=file]")!;
  fireEvent.change(input, { target: { files: [new File(["new"], name)] } });
}

describe("uploading into a channel's Files tab (T-122)", () => {
  it("offers to make a file of the same name the new version of the one already there", async () => {
    await upload("plan.TXT");
    fireEvent.click(await screen.findByRole("button", { name: "files.uploadNewVersion" }));
    await waitFor(() => expect(calls.some(([name]) => name === "addFileVersion")).toBe(true));
    expect(calls.find(([name]) => name === "addFileVersion")![1]).toEqual(["f1", "up1", undefined]);
    expect(calls.some(([name]) => name === "addChannelFile")).toBe(false);
  });

  it("keeps both when the person declines, and asks nothing for a new name", async () => {
    await upload("Plan.txt");
    fireEvent.click(await screen.findByRole("button", { name: "files.transferKeepBoth" }));
    await waitFor(() => expect(calls.some(([name]) => name === "addChannelFile")).toBe(true));
    cleanup();
    await upload("Budget.txt");
    await waitFor(() => expect(calls.filter(([name]) => name === "addChannelFile")).toHaveLength(2));
    expect(screen.queryByRole("button", { name: "files.transferKeepBoth" })).toBeNull();
    expect(calls.some(([name]) => name === "addFileVersion")).toBe(false);
  });
});
