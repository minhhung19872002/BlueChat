import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

vi.mock("../../realtime/gateway", () => ({ onEvent: () => () => undefined }));
const start = vi.fn(() => Promise.resolve());
vi.mock("../../media/CallProvider", () => ({ useCalls: () => ({ start, inCall: false }) }));
const history = vi.fn();
vi.mock("../../api/calls", async (original) => ({
  ...(await original<typeof import("../../api/calls")>()),
  callsApi: { history: () => history() },
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { default: CallsPage, describe: describeCall } = await import("./CallsPage");

const entry = (over: object) => ({ callId: "c", conversationId: "chat", video: false, outgoing: false, myResponse: 1, state: 2,
  startedAt: "2026-11-30T08:00:00Z", durationSeconds: 65, others: [{ userId: "a", displayName: "Alice" }], ...over });

describe("calls page", () => {
  it("names each call from my side", () => {
    expect(describeCall(entry({ myResponse: 3 }))).toBe("calls.missed");
    expect(describeCall(entry({ myResponse: 2 }))).toBe("calls.declined");
    expect(describeCall(entry({ outgoing: true }))).toBe("calls.outgoing");
    expect(describeCall(entry({ outgoing: true, durationSeconds: null }))).toBe("calls.outgoingUnanswered");
    expect(describeCall(entry({}))).toBe("calls.incoming");
  });

  it("lists the history and calls back", async () => {
    history.mockResolvedValue([entry({ callId: "1", myResponse: 3, durationSeconds: null }), entry({ callId: "2", outgoing: true, conversationId: "chat2" })]);
    render(<QueryClientProvider client={new QueryClient()}><CallsPage /></QueryClientProvider>);
    expect(await screen.findByText("Missed call")).toBeTruthy();
    expect(screen.getByText("Outgoing · 1:05")).toBeTruthy();
    fireEvent.click(screen.getAllByRole("button", { name: "Video call Alice" })[1]!);
    expect(start).toHaveBeenCalledWith("chat2", true);
  });

  it("shows the empty state without calls", async () => {
    history.mockResolvedValue([]);
    render(<QueryClientProvider client={new QueryClient()}><CallsPage /></QueryClientProvider>);
    expect(await screen.findAllByText("No calls yet")).not.toHaveLength(0);
  });
});
