import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import FilesPage from "./FilesPage";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
vi.mock("../../store/session", () => ({ useSession: (pick: (state: { settings: { timeZone: null; hourCycle: null } }) => unknown) => pick({ settings: { timeZone: null, hourCycle: null } }) }));
const { api } = vi.hoisted(() => ({ api: { filesOverview: vi.fn(), setFileFavorite: vi.fn() } }));
vi.mock("../../api/client", () => ({ api }));
const { fileText, fileObjectUrl } = vi.hoisted(() => ({ fileText: vi.fn(), fileObjectUrl: vi.fn() }));
vi.mock("../../api/tus", () => ({ fileObjectUrl, fileText }));
afterEach(cleanup);

function Where() { const location = useLocation(); return <p>at {location.pathname + location.search}</p>; }

describe("files page", () => {
  it("switches between views and opens a file where it was sent", async () => {
    api.filesOverview.mockResolvedValue([{ fileId: "f1", name: "plan.pdf", size: 2048, messageId: "m1", conversationId: "p1", sequence: 1,
      teamId: "t1", channelId: "ch1", sentAt: "2026-11-30T00:00:00Z", place: "Legal · General" }]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter initialEntries={["/files"]}><Routes>
      <Route path="/files" element={<FilesPage />} /><Route path="/teams" element={<Where />} /></Routes></MemoryRouter></QueryClientProvider>);
    fireEvent.click(screen.getByRole("button", { name: "files.view.inTeams" }));
    await waitFor(() => expect(api.filesOverview).toHaveBeenLastCalledWith("inTeams"));
    fireEvent.click(await screen.findByRole("button", { name: /plan\.pdf/ }));
    fireEvent.click(screen.getByRole("button", { name: "files.openWhere" }));
    expect(await screen.findByText("at /teams?team=t1&channel=ch1&post=p1")).toBeTruthy();
  });

  it("marks a file as a favorite and lists favorites in their own view (T-735)", async () => {
    api.filesOverview.mockResolvedValue([{ fileId: "f1", name: "plan.pdf", size: 2048, messageId: "m1", conversationId: "c1", sequence: 1,
      teamId: null, channelId: null, sentAt: "2026-11-30T00:00:00Z", place: "Ann", favorite: false }]);
    api.setFileFavorite.mockResolvedValue(undefined);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter initialEntries={["/files"]}><Routes>
      <Route path="/files" element={<FilesPage />} /></Routes></MemoryRouter></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("button", { name: /plan\.pdf/ }));
    const mark = screen.getByRole("button", { name: "files.favorite" });
    expect(mark.getAttribute("aria-pressed")).toBe("false");
    fireEvent.click(mark);
    await waitFor(() => expect(api.setFileFavorite).toHaveBeenCalledWith("f1", true));
    fireEvent.click(screen.getByRole("button", { name: "files.view.favorites" }));
    await waitFor(() => expect(api.filesOverview).toHaveBeenLastCalledWith("favorites"));
  });

  it("narrows the files shared with me to one person's (T-362)", async () => {
    const hit = (id: string, name: string, sender: string, senderName: string) => ({ fileId: id, name, size: 10, messageId: `m-${id}`, conversationId: "c1",
      sequence: 1, teamId: null, channelId: null, sentAt: "2026-11-30T00:00:00Z", place: "Chat", senderId: sender, senderName });
    api.filesOverview.mockResolvedValue([hit("f1", "from-lan.pdf", "u2", "Lan"), hit("f2", "from-an.pdf", "u3", "An"), hit("f3", "lan-again.txt", "u2", "Lan")]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter initialEntries={["/files"]}><FilesPage /></MemoryRouter></QueryClientProvider>);
    await screen.findByRole("button", { name: /from-an\.pdf/ });
    expect(screen.queryByRole("combobox", { name: "files.sharedBy" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "files.view.sharedWithMe" }));
    const sharer = await screen.findByRole("combobox", { name: "files.sharedBy" }) as HTMLSelectElement;
    expect([...sharer.options].map((option) => option.text)).toEqual(["files.anyone", "An", "Lan"]);
    fireEvent.change(sharer, { target: { value: "u2" } });
    expect(screen.queryByRole("button", { name: /from-an\.pdf/ })).toBeNull();
    expect(screen.getByRole("button", { name: /lan-again\.txt/ })).toBeTruthy();
    // Another view shows every file again.
    fireEvent.click(screen.getByRole("button", { name: "files.view.recent" }));
    expect(await screen.findByRole("button", { name: /from-an\.pdf/ })).toBeTruthy();
  });

  it("shows a small text file as plain text", async () => {
    api.filesOverview.mockResolvedValue([{ fileId: "f2", name: "notes.txt", size: 20, messageId: "m2", conversationId: "c2", sequence: 3,
      teamId: null, channelId: null, sentAt: "2026-11-30T00:00:00Z", place: "Chat" }]);
    fileText.mockResolvedValue("<b>not html</b>");
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><FilesPage /></MemoryRouter></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("button", { name: /notes\.txt/ }));
    fireEvent.click(screen.getByRole("button", { name: "files.preview" }));
    expect((await screen.findByLabelText("files.previewOf")).textContent).toBe("<b>not html</b>");
  });

  it("shows an image the server marked safe in place, and offers nothing for unsafe types", async () => {
    api.filesOverview.mockResolvedValue([
      { fileId: "f3", name: "chart.png", size: 5000, messageId: "m3", conversationId: "c3", sequence: 1, teamId: null, channelId: null,
        sentAt: "2026-11-30T00:00:00Z", place: "Chat", contentType: "image/png", inline: true },
      { fileId: "f4", name: "page.svg", size: 500, messageId: "m4", conversationId: "c3", sequence: 2, teamId: null, channelId: null,
        sentAt: "2026-11-30T00:00:00Z", place: "Chat", contentType: "image/svg+xml", inline: false },
    ]);
    fileObjectUrl.mockResolvedValue("blob:chart");
    URL.revokeObjectURL = vi.fn();
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><FilesPage /></MemoryRouter></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("button", { name: /chart\.png/ }));
    fireEvent.click(screen.getByRole("button", { name: "files.preview" }));
    expect((await screen.findByRole("img", { name: "chart.png" })).getAttribute("src")).toBe("blob:chart");
    fireEvent.click(screen.getByRole("button", { name: /page\.svg/ }));
    expect(screen.queryByRole("button", { name: "files.preview" })).toBeNull();
  });
});
