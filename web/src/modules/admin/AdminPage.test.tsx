import { cleanup, fireEvent, render, screen, within } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { useSession } from "../../store/session";

vi.mock("./TeamsAdmin", () => ({ TeamsAdmin: () => <p>teams view</p> }));
vi.mock("./UsageAdmin", () => ({ UsageAdmin: () => <p>usage view</p> }));
vi.mock("./TeamUsageAdmin", () => ({ TeamUsageAdmin: () => <p>team usage view</p> }));
vi.mock("./CallMonitorAdmin", () => ({ CallMonitorAdmin: () => <p>monitor view</p> }));
vi.mock("./CallQualityAdmin", () => ({ CallQualityAdmin: () => <p>quality view</p> }));
const { default: AdminPage } = await import("./AdminPage");
afterEach(cleanup);

const show = (path: string, permissions = ["chat.admin.teams.view", "chat.admin.reports.view"]) => {
  useSession.setState({ me: { userId: "me", permissions } as never });
  render(<MemoryRouter initialEntries={[path]}><AdminPage /></MemoryRouter>);
};

describe("the admin page (T-908)", () => {
  it("lists only what the person may see and shows one section at a time", () => {
    show("/admin");
    const list = within(screen.getByRole("navigation"));
    expect(list.getAllByRole("link").map((link) => link.textContent)).toEqual(["Teams", "Usage", "Team usage", "Meetings and calls", "Call quality"]);
    expect(screen.getByText("teams view")).toBeTruthy();
    expect(screen.queryByText("usage view")).toBeNull();
    fireEvent.click(list.getByRole("link", { name: "Usage" }));
    expect(screen.getByText("usage view")).toBeTruthy();
    expect(screen.queryByText("teams view")).toBeNull();
    expect(list.getByRole("link", { name: "Usage" }).getAttribute("aria-current")).toBe("page");
    fireEvent.change(screen.getByRole("combobox", { name: "Section" }), { target: { value: "quality" } });
    expect(screen.getByText("quality view")).toBeTruthy();
  });

  it("opens the section in the address, the first one for a section the person may not see, and everything for all", () => {
    show("/admin?s=teamUsage");
    expect(screen.getByText("team usage view")).toBeTruthy();
    cleanup();
    show("/admin?s=audit");
    expect(screen.getByText("teams view")).toBeTruthy();
    cleanup();
    show("/admin?s=all");
    for (const view of ["teams view", "usage view", "team usage view", "monitor view", "quality view"]) expect(screen.getByText(view)).toBeTruthy();
  });
});
