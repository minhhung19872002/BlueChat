import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { GetDesktopAppCard } from "./GetDesktopAppCard";

const answer = (body: string, ok = true) => vi.stubGlobal("fetch", vi.fn(() => Promise.resolve(new Response(body, { status: ok ? 200 : 404 }))));
const release = (url: string) => JSON.stringify({ product: "bluechat-desktop", version: "1.1.0", url, size: 60_000_000 });
const agent = (value: string) => vi.spyOn(navigator, "userAgent", "get").mockReturnValue(value);
const show = () => render(<QueryClientProvider client={new QueryClient()}><GetDesktopAppCard /></QueryClientProvider>);
afterEach(() => { cleanup(); vi.unstubAllGlobals(); vi.restoreAllMocks(); delete (window as unknown as { chrome?: unknown }).chrome; });

describe("getting the Windows app (T-901)", () => {
  it("offers the release this server publishes", async () => {
    agent("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
    const url = `${window.location.origin}/desktop/BlueChat-1.1.0-windows-x64.zip`;
    answer(release(url));
    show();
    expect((await screen.findByRole("link", { name: /Download/ })).getAttribute("href")).toBe(url);
    expect(screen.getByText(/1\.1\.0/).textContent).toContain("58 MB");
  });

  it("offers the installer when the release has one (T-904)", async () => {
    agent("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
    const setup = `${window.location.origin}/desktop/BlueChat-1.4.0-setup.exe`;
    answer(JSON.stringify({ version: "1.4.0", url: `${window.location.origin}/desktop/app.zip`, setup, size: 1 }));
    show();
    expect((await screen.findByRole("link", { name: /Download/ })).getAttribute("href")).toBe(setup);
  });

  it.each([
    ["nothing is published", () => answer("", false)],
    ["the server answers with a page", () => answer("<!doctype html>")],
    ["the download is on another server", () => answer(release("https://elsewhere.test/BlueChat.zip"))],
  ])("shows nothing when %s", async (_, given) => {
    agent("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
    given();
    const { container } = show();
    await waitFor(() => expect(fetch).toHaveBeenCalled());
    await new Promise((done) => setTimeout(done, 20));
    expect(container.textContent).toBe("");
  });

  it("does not ask in the app itself, nor on other systems", () => {
    answer("{}");
    agent("Mozilla/5.0 (Macintosh)");
    show();
    agent("Mozilla/5.0 (Windows NT 10.0)");
    (window as unknown as { chrome?: unknown }).chrome = { webview: { postMessage: vi.fn(), addEventListener: vi.fn(), removeEventListener: vi.fn() } };
    show();
    expect(fetch).not.toHaveBeenCalled();
  });
});
