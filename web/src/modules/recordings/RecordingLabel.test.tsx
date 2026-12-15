import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, render, screen } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const request = vi.fn();
vi.mock("../../api/client", () => ({ request: (...args: unknown[]) => request(...args) }));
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
