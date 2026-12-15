import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, render, screen } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const request = vi.fn();
vi.mock("../../api/client", () => ({ request: (...args: unknown[]) => request(...args) }));
vi.mock("../../config", () => ({ config: () => ({ apiUrl: "" }) }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { default: RecordingPage } = await import("./RecordingPage");

const show = () => render(<QueryClientProvider client={new QueryClient()}><MemoryRouter initialEntries={["/recordings/r1"]}>
  <Routes><Route path="/recordings/:id" element={<RecordingPage />} /></Routes></MemoryRouter></QueryClientProvider>);

describe("a recording's sensitivity label (T-612)", () => {
  it("shows the label the meeting had when recording started", async () => {
    request.mockResolvedValue({ id: "r1", callId: "c1", conversationId: "m1", status: 2, startedAt: "2026-12-15T08:00:00Z", endedAt: "2026-12-15T08:01:00Z",
      durationMs: 60000, label: "Confidential", manifest: { version: 1, durationMs: 60000, streams: [], events: [] } });
    show();
    expect(await screen.findByText("Sensitivity: Confidential")).toBeTruthy();
  });

  it("shows none without one", async () => {
    request.mockResolvedValue({ id: "r1", callId: "c1", conversationId: "m1", status: 2, startedAt: "2026-12-15T08:00:00Z", endedAt: null,
      durationMs: 60000, label: null, manifest: { version: 1, durationMs: 60000, streams: [], events: [] } });
    show();
    await screen.findByRole("heading", { level: 1 });
    expect(screen.queryByText(/Sensitivity:/)).toBeNull();
  });
});

describe("a channel meeting's recording to watch only (T-669)", () => {
  const recording = (downloadable?: boolean) => ({ id: "r1", callId: "c1", conversationId: "m1", status: 2, startedAt: "2026-12-15T08:00:00Z", endedAt: null,
    durationMs: 1000, downloadable, manifest: { version: 1, durationMs: 1000, events: [],
      streams: [{ id: "a", kind: "audio", file: "audio-a.webm", startMs: 0, durationMs: 1000 }] } });

  it("offers its files to save, as downloads", async () => {
    request.mockResolvedValue(recording(true));
    show();
    const link = await screen.findByRole("link", { name: /audio-a\.webm/ });
    expect(link.getAttribute("href")).toMatch(/\/api\/v1\/recordings\/r1\/files\/audio-a\.webm\?download=true$/);
  });

  it("says so and offers nothing to save when the organisation blocks downloads", async () => {
    request.mockResolvedValue(recording(false));
    show();
    expect(await screen.findByText("You can watch this recording but your organisation doesn't let you download it.")).toBeTruthy();
    expect(screen.queryByRole("link", { name: /audio-a\.webm/ })).toBeNull();
  });
});

describe("a recording's link to share (T-701)", () => {
  it("copies this page's address and says so", async () => {
    const writeText = vi.fn(() => Promise.resolve());
    vi.stubGlobal("navigator", { ...navigator, clipboard: { writeText } });
    request.mockResolvedValue({ id: "r1", callId: "c1", conversationId: "m1", status: 2, startedAt: "2026-12-15T08:00:00Z", endedAt: null,
      durationMs: 1000, manifest: { version: 1, durationMs: 1000, streams: [], events: [] } });
    show();
    (await screen.findByRole("button", { name: "Copy link" })).click();
    expect(writeText).toHaveBeenCalledWith(`${window.location.origin}/recordings/r1`);
    expect((await screen.findByRole("status")).textContent).toBe("Link copied. Only people allowed to watch this recording can open it.");
    vi.unstubAllGlobals();
  });
});
