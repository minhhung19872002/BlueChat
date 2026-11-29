import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { TeamsWorkspace } from "./TeamsWorkspace";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(cleanup);

describe("teams workspace", () => {
  const teams = [{ id: "t1", name: "Project", channels: [{ id: "c1", name: "General" }, { id: "c2", name: "Ideas" }] }];

  it("distinguishes unavailable data from an empty list", () => {
    render(<TeamsWorkspace teams={[]} selected={null} unavailable />);
    expect(screen.getByRole("heading", { name: "teams.unavailableTitle" })).toBeTruthy();
    expect(screen.queryByRole("textbox")).toBeNull();
  });

  it("expands, filters, and selects channels", () => {
    const select = vi.fn();
    render(<TeamsWorkspace teams={teams} selected={null} onSelect={select} />);
    fireEvent.click(screen.getByRole("button", { name: "Project" }));
    expect(screen.queryByRole("button", { name: "Ideas" })).toBeNull();
    fireEvent.change(screen.getByRole("textbox", { name: "teams.search" }), { target: { value: "ideas" } });
    expect(screen.queryByRole("button", { name: "General" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Ideas" }));
    expect(select).toHaveBeenCalledWith({ teamId: "t1", channelId: "c2" });
  });
});
