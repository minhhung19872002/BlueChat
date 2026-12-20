import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it } from "vitest";
import "../../i18n";
import { useSession } from "../../store/session";
import type { Me } from "../../api/types";
import AppsPage from "./AppsPage";

const me = (blockedApps: string[], uploadCustomApps = false) => ({
  userId: "u1", tenantId: "t1", tenantName: "Acme", displayName: "An", email: null, isGuest: false, permissions: [],
  settings: {}, blockedApps, appSetup: { pinnedApps: [], userPinning: true, uploadCustomApps },
}) as unknown as Me;

describe("apps page", () => {
  beforeEach(() => useSession.getState().clear());
  afterEach(cleanup);

  it("lists BlueChat's apps and says which the policy blocks", () => {
    useSession.getState().setMe(me(["polls"]));
    render(<AppsPage />);
    expect(screen.getByRole("button", { name: /Incoming webhook/ })).toBeTruthy();
    expect(screen.getByRole("button", { name: /Polls.*Blocked/ })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: /Polls/ }));
    expect(screen.getByRole("status").textContent).toContain("blocks this app");
    fireEvent.click(screen.getByRole("button", { name: /Website/ }));
    expect(screen.queryByRole("status")).toBeNull();
  });

  it("finds an app by name (T-816)", () => {
    useSession.getState().setMe(me([]));
    render(<AppsPage />);
    fireEvent.change(screen.getByRole("searchbox", { name: "Find an app" }), { target: { value: "POLL" } });
    expect(screen.getByRole("button", { name: /Polls/ })).toBeTruthy();
    expect(screen.queryByRole("button", { name: /Incoming webhook/ })).toBeNull();
    fireEvent.change(screen.getByRole("searchbox", { name: "Find an app" }), { target: { value: "zzz" } });
    expect(screen.getByText("No apps match.")).toBeTruthy();
  });

  it("on a phone shows the chosen app instead of the list, with a way back (BUG-143)", () => {
    useSession.getState().setMe(me([]));
    const { container } = render(<AppsPage />);
    const page = container.querySelector(".bc-apps-page")!;
    expect(page.classList.contains("bc-apps-detail-open")).toBe(false);
    fireEvent.click(screen.getByRole("button", { name: /Polls/ }));
    expect(page.classList.contains("bc-apps-detail-open")).toBe(true);
    fireEvent.click(screen.getByRole("button", { name: "Back to apps" }));
    expect(page.classList.contains("bc-apps-detail-open")).toBe(false);
  });

  it("offers the person's custom apps only when the app setup policy lets them upload (T-214)", () => {
    useSession.getState().setMe(me([]));
    const { unmount } = render(<AppsPage />);
    expect(screen.queryByRole("button", { name: "Your custom apps" })).toBeNull();
    unmount();
    useSession.getState().setMe(me([], true));
    render(<AppsPage />);
    expect(screen.getByRole("button", { name: "Your custom apps" })).toBeTruthy();
  });
});
