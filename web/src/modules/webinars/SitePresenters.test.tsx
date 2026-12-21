import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const api = vi.hoisted(() => ({ sitePresenters: vi.fn(), saveSitePresenters: vi.fn() }));
vi.mock("../../api/webinars", async (original) => ({ ...(await original<typeof import("../../api/webinars")>()), webinarsApi: api }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { SitePresenters } = await import("./SitePresenters");
const person = (name: string, extra: object = {}) => ({ id: name, name, external: false, hidden: false, ...extra });

describe("presenters on the event site (T-865)", () => {
  it("shows which six appear, moves one to the top and hides one", async () => {
    const people = ["Pat", "Sam", "Tom", "Uma", "Val", "Wes", "Xia"].map((n) => person(n, n === "Sam" ? { external: true } : {}));
    api.sitePresenters.mockResolvedValue(people);
    api.saveSitePresenters.mockImplementation((_: string, order: string[], hidden: string[]) =>
      Promise.resolve(order.map((id) => ({ ...person(id), hidden: hidden.includes(id) }))));
    render(<QueryClientProvider client={new QueryClient()}><SitePresenters meetingId="m1" /></QueryClientProvider>);
    const xia = await screen.findByRole("listitem", { name: "Xia" });
    expect(xia.textContent).toContain("not on the site");
    expect(screen.getByRole("listitem", { name: "Sam" }).textContent).toContain("external");
    fireEvent.click(within(xia).getByRole("button", { name: "To top" }));
    await waitFor(() => expect(api.saveSitePresenters).toHaveBeenCalledWith("m1", ["Xia", "Pat", "Sam", "Tom", "Uma", "Val", "Wes"], []));
    await waitFor(() => expect(screen.getAllByRole("listitem")[0]!.getAttribute("aria-label")).toBe("Xia"));
    fireEvent.click(within(screen.getByRole("listitem", { name: "Pat" })).getByRole("button", { name: "Hide from attendees" }));
    await waitFor(() => expect(api.saveSitePresenters).toHaveBeenLastCalledWith("m1", ["Xia", "Pat", "Sam", "Tom", "Uma", "Val", "Wes"], ["Pat"]));
    await waitFor(() => expect(screen.getByRole("listitem", { name: "Wes" }).textContent).toContain("on the site"));
  });
});
