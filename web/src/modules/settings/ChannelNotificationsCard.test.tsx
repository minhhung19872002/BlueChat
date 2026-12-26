import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string, vars?: Record<string, string>) => vars?.name ? `${key}:${vars.name}` : key }) }));
const { teams, set } = vi.hoisted(() => ({ teams: vi.fn(), set: vi.fn() }));
vi.mock("../../api/client", () => ({ api: { teams: () => teams(), setChannelNotifications: (...a: unknown[]) => set(...a) } }));
afterEach(cleanup);
const { ChannelNotificationsCard, isCustomised } = await import("./ChannelNotificationsCard");

const plain = { newPosts: false, banner: true, includeThreadReplies: false, muted: false, tagMentions: true };

describe("manage channel notifications in one place (T-828)", () => {
  it("lists channels by team, filters the customised ones and changes a channel's level", async () => {
    teams.mockResolvedValue([
      { id: "t1", name: "Sales", channels: [{ id: "c1", name: "General", notifications: null }, { id: "c2", name: "Deals", notifications: { ...plain, newPosts: true } },
        { id: "c3", name: "Old", archived: true, notifications: null }] },
      { id: "t2", name: "Ops", channels: [{ id: "c4", name: "Alerts", notifications: { ...plain, muted: true } }] },
    ]);
    set.mockResolvedValue({});
    render(<QueryClientProvider client={new QueryClient()}><ChannelNotificationsCard /></QueryClientProvider>);
    const sales = await screen.findByRole("region", { name: "Sales" });
    expect((within(sales).getByLabelText("settings.channelNotify.levelOf:General") as HTMLSelectElement).value).toBe("mentions");
    expect((within(sales).getByLabelText("settings.channelNotify.levelOf:Deals") as HTMLSelectElement).value).toBe("all");
    expect(screen.queryByLabelText("settings.channelNotify.levelOf:Old")).toBeNull();
    expect((screen.getByLabelText("settings.channelNotify.levelOf:Alerts") as HTMLSelectElement).value).toBe("mute");

    fireEvent.click(screen.getByRole("checkbox", { name: "settings.channelNotify.onlyCustomised" }));
    expect(screen.queryByLabelText("settings.channelNotify.levelOf:General")).toBeNull();
    expect(screen.getByLabelText("settings.channelNotify.levelOf:Deals")).toBeTruthy();

    fireEvent.change(screen.getByLabelText("settings.channelNotify.levelOf:Alerts"), { target: { value: "all" } });
    await waitFor(() => expect(set).toHaveBeenCalledWith("t2", "c4", { notifyNewPosts: true, muted: false }));
    fireEvent.change(screen.getByLabelText("settings.channelNotify.levelOf:Deals"), { target: { value: "mute" } });
    await waitFor(() => expect(set).toHaveBeenCalledWith("t1", "c2", { muted: true }));
  });

  it("counts only changes from the defaults as customised", () => {
    expect(isCustomised(null)).toBe(false);
    expect(isCustomised(plain)).toBe(false);
    expect(isCustomised({ ...plain, banner: false })).toBe(true);
    expect(isCustomised({ ...plain, followNewPosts: true })).toBe(true); // T-981
  });
});
