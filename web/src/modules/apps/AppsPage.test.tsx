import { fireEvent, render, screen } from "@testing-library/react";
import { beforeEach, describe, expect, it } from "vitest";
import "../../i18n";
import { useSession } from "../../store/session";
import type { Me } from "../../api/types";
import AppsPage from "./AppsPage";

const me = (blockedApps: string[]) => ({
  userId: "u1", tenantId: "t1", tenantName: "Acme", displayName: "An", email: null, isGuest: false, permissions: [],
  settings: {}, blockedApps,
}) as unknown as Me;

describe("apps page", () => {
  beforeEach(() => useSession.getState().clear());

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
});
