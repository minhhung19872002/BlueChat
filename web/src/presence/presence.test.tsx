import { act, cleanup, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
let handler: ((event: { type: string; payload: unknown }) => void) | null = null;
vi.mock("../realtime/gateway", () => ({ onEvent: (next: typeof handler) => { handler = next; return () => undefined; } }));
const { presenceApi } = vi.hoisted(() => ({ presenceApi: { get: vi.fn() } }));
vi.mock("../api/presence", () => ({ presenceApi, Availability: { Available: 0, Busy: 1, DoNotDisturb: 2, BeRightBack: 3, Away: 4, Offline: 5 }, WorkLocation: { Office: 1, Remote: 2 } }));
afterEach(cleanup);

describe("presence dots", () => {
  it("load the people shown together and follow changes", async () => {
    presenceApi.get.mockResolvedValue([{ userId: "u1", availability: 1, message: null, showMessageWhenMessaging: false, outOfOffice: false, outOfOfficeMessage: null }]);
    const { PresenceDot } = await import("./PresenceDot");
    render(<PresenceDot userId="u1" />);
    expect(await screen.findByRole("img", { name: "presence.busy" })).toBeTruthy();
    expect(presenceApi.get).toHaveBeenCalledWith(["u1"]);
    act(() => handler?.({ type: "presence.changed", payload: { userId: "u1", availability: 4, message: null, showMessageWhenMessaging: false, outOfOffice: true, outOfOfficeMessage: "x" } }));
    expect(screen.getByRole("img", { name: "presence.away · presence.outOfOffice" })).toBeTruthy();

    // Joining a meeting: the server says to look again, and the dot reads "In a meeting".
    presenceApi.get.mockResolvedValue([{ userId: "u1", availability: 1, message: null, showMessageWhenMessaging: false, outOfOffice: false, outOfOfficeMessage: null,
      activity: "InAMeeting" }]);
    act(() => handler?.({ type: "presence.stale", payload: { userId: "u1" } }));
    expect(await screen.findByRole("img", { name: "presence.inAMeeting" })).toBeTruthy();

    // Sharing their screen: Do not disturb's dot, read as "Presenting".
    presenceApi.get.mockResolvedValue([{ userId: "u1", availability: 2, message: null, showMessageWhenMessaging: false, outOfOffice: false, outOfOfficeMessage: null,
      activity: "Presenting" }]);
    act(() => handler?.({ type: "presence.stale", payload: { userId: "u1" } }));
    const presenting = await screen.findByRole("img", { name: "presence.presenting" });
    expect(presenting.className).toContain("bc-presence-dnd");
  });

  it("someone who comes back into view is asked for again, not shown as they were long ago (BUG-319)", async () => {
    presenceApi.get.mockResolvedValue([{ userId: "u2", availability: 0, message: null, showMessageWhenMessaging: false, outOfOffice: false, outOfOfficeMessage: null }]);
    const { PresenceDot } = await import("./PresenceDot");
    const list = render(<PresenceDot userId="u2" />);
    expect(await screen.findByRole("img", { name: "presence.available" })).toBeTruthy();
    list.unmount(); // another screen: nobody watches, so no change is heard
    presenceApi.get.mockResolvedValue([{ userId: "u2", availability: 2, message: null, showMessageWhenMessaging: false, outOfOffice: false, outOfOfficeMessage: null }]);
    render(<PresenceDot userId="u2" />);
    expect(await screen.findByRole("img", { name: "presence.dnd" })).toBeTruthy();
  });
});
