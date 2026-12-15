import { cleanup, render, screen, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";
import type { CallSnapshot } from "./callConnection";

afterEach(cleanup);
const { CallHealthPanel } = await import("./CallHealthPanel");

const report = new Map([
  ["pair", { id: "pair", type: "candidate-pair", nominated: true, currentRoundTripTime: 0.08 }],
  ["in-a", { id: "in-a", type: "inbound-rtp", kind: "audio", timestamp: 1, packetsReceived: 300, packetsLost: 0, jitter: 0.004 }],
]) as unknown as RTCStatsReport;

describe("call health panel (T-699)", () => {
  it("shows the connection's numbers in network, audio, video and screen sharing", async () => {
    const stats = vi.fn(() => Promise.resolve(report));
    const snapshot = { video: new Map() } as unknown as CallSnapshot;
    render(<CallHealthPanel connection={{ stats, localScreen: null }} snapshot={snapshot} onClose={() => undefined} />);
    const network = await screen.findByRole("region", { name: "Network" });
    expect(within(network).getByText("80 ms")).toBeTruthy();
    expect(within(screen.getByRole("region", { name: "Audio" })).getByText("4 ms")).toBeTruthy();
    expect(screen.getByRole("region", { name: "Video" })).toBeTruthy();
    expect(screen.getByRole("region", { name: "Screen sharing" })).toBeTruthy();
    expect(stats).toHaveBeenCalled();
  });

  it("says so when the numbers can't be read", async () => {
    const stats = vi.fn(() => Promise.reject(new Error("closed")));
    render(<CallHealthPanel connection={{ stats, localScreen: null }} snapshot={{ video: new Map() } as unknown as CallSnapshot} onClose={() => undefined} />);
    expect((await screen.findByRole("alert")).textContent).toBe("The numbers can't be read right now.");
  });
});
