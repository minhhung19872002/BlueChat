import { act, cleanup, render, screen } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import { InAppNotifications } from "./InAppNotifications";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string, values?: Record<string, string>) => values?.name ? `${key}:${values.name}` : key }) }));
let handler: ((event: { type: string }) => void) | null = null;
vi.mock("../realtime/gateway", () => ({ onEvent: (next: typeof handler) => { handler = next; return () => undefined; } }));
const { latestActivity, playChime, sound } = vi.hoisted(() => ({ latestActivity: vi.fn(), playChime: vi.fn(), sound: { on: true } }));
vi.mock("../api/activityBadge", () => ({ latestActivity }));
vi.mock("./chime", () => ({ playChime }));
vi.mock("../store/session", () => ({ useSession: (pick: (state: { settings: { notificationSound: boolean } }) => unknown) => pick({ settings: { notificationSound: sound.on } }) }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

describe("in-app notifications", () => {
  it("show new activity with a sound outside the Activity page, and nothing on it", async () => {
    latestActivity.mockResolvedValue({ id: "a1", kind: 0, actorName: "Ann", place: "On call", preview: "xem giúp", detail: null });
    const view = render(<MemoryRouter initialEntries={["/chat"]}><InAppNotifications /></MemoryRouter>);
    await act(async () => { handler?.({ type: "activity.new" }); await Promise.resolve(); });
    expect(await screen.findByText("activity.text.mention:Ann")).toBeTruthy();
    expect(playChime).toHaveBeenCalledTimes(1);
    view.unmount();
    sound.on = false;
    render(<MemoryRouter initialEntries={["/activity"]}><InAppNotifications /></MemoryRouter>);
    await act(async () => { handler?.({ type: "activity.new" }); await Promise.resolve(); });
    expect(latestActivity).toHaveBeenCalledTimes(1);
  });
});
