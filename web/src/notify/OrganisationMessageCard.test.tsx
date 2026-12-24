import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { useActiveCall } from "../media/activeCall";
import { OrganisationMessageCard } from "./OrganisationMessageCard";

const { list, report } = vi.hoisted(() => ({ list: vi.fn(), report: vi.fn() }));
vi.mock("../api/organisationMessages", () => ({ organisationMessages: list, reportOrganisationMessage: report }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));

const message = (id: string, more = {}) => ({ id, title: `Title ${id}`, body: "a\n<b>b</b>", buttonText: "Open", buttonUrl: "https://news.example/", urgent: false, endAt: null, ...more });
beforeEach(() => { list.mockReset(); report.mockReset().mockResolvedValue(undefined); useActiveCall.getState().set(null); });
afterEach(cleanup);

it("shows one message at a time as plain text, and tells what happened to it (P-CHAT-18)", async () => {
  list.mockResolvedValue([message("m0", { endAt: "2026-12-02T00:00:00Z" }), message("m1", { urgent: true }), message("m2")]);
  render(<OrganisationMessageCard />);
  expect(await screen.findByText("Title m1")).toBeTruthy();
  expect(screen.queryByText("Title m0")).toBeNull();
  expect(screen.queryByText("Title m2")).toBeNull();
  expect(screen.getByRole("alert").textContent).toContain("<b>b</b>");
  await waitFor(() => expect(report.mock.calls).toEqual([["m1", "SHOWN"]])); // sent just after the card is drawn
  const link = screen.getByRole("link", { name: "Open" });
  expect(link.getAttribute("rel")).toContain("noopener");
  link.addEventListener("click", (event) => event.preventDefault());
  fireEvent.click(link);
  fireEvent.click(screen.getByRole("button", { name: "orgMessage.close" }));
  expect(screen.getByText("Title m2")).toBeTruthy();
  expect(report.mock.calls.slice(1)).toEqual([["m1", "CLICKED"], ["m1", "DISMISSED"], ["m2", "SHOWN"]]);
});

it("waits until the call is over, and stays away when nothing can be read (P-CHAT-18)", async () => {
  useActiveCall.getState().set("c1");
  list.mockResolvedValue([message("m1")]);
  const view = render(<OrganisationMessageCard />);
  await act(async () => { await Promise.resolve(); });
  expect(screen.queryByText("Title m1")).toBeNull();
  expect(report).not.toHaveBeenCalled();
  act(() => useActiveCall.getState().set(null));
  expect(screen.getByText("Title m1")).toBeTruthy();
  view.unmount();
  list.mockRejectedValue(new Error("down"));
  render(<OrganisationMessageCard />);
  await act(async () => { await Promise.resolve(); });
  expect(screen.queryByRole("status")).toBeNull();
});
