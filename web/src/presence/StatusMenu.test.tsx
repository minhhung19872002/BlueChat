import { afterEach, describe, expect, it, vi } from "vitest";

const { presenceApi } = vi.hoisted(() => ({ presenceApi: { setWorkLocation: vi.fn(), setStatus: vi.fn() } }));
vi.mock("../api/presence", () => ({ presenceApi, Availability: { Available: 0, Busy: 1, DoNotDisturb: 2, BeRightBack: 3, Away: 4, Offline: 5 },
  WorkLocation: { Office: 1, Remote: 2 } }));
const remembered = vi.hoisted(() => vi.fn());
vi.mock("./presenceStore", () => ({ rememberPresence: remembered }));
afterEach(() => vi.clearAllMocks());

const { chooseWorkLocation, workLocationLabelKey } = await import("./StatusMenu");

describe("work location for the day (T-476)", () => {
  it("lasts until the end of my day here and is shown at once", async () => {
    const presence = { userId: "me", availability: 0, workLocation: 1 };
    presenceApi.setWorkLocation.mockResolvedValue({ presence });
    const now = new Date(2026, 11, 14, 9, 30);
    await chooseWorkLocation(1, now);
    const [location, until] = presenceApi.setWorkLocation.mock.calls[0]!;
    expect(location).toBe(1);
    const end = new Date(until as string);
    expect([end.getFullYear(), end.getMonth(), end.getDate(), end.getHours(), end.getMinutes()]).toEqual([2026, 11, 14, 23, 59]);
    expect(remembered).toHaveBeenCalledWith(presence);
  });

  it("clears without an end, and names each place", async () => {
    presenceApi.setWorkLocation.mockResolvedValue({ presence: { userId: "me", availability: 0 } });
    await chooseWorkLocation(null);
    expect(presenceApi.setWorkLocation).toHaveBeenCalledWith(null, null);
    expect(workLocationLabelKey(1)).toBe("presence.workOffice");
    expect(workLocationLabelKey(2)).toBe("presence.workRemote");
  });
});
