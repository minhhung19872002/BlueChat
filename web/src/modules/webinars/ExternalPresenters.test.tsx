import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const api = vi.hoisted(() => ({ externalPresenters: vi.fn(), addExternalPresenter: vi.fn(), renewExternalPresenterLink: vi.fn(), removeExternalPresenter: vi.fn() }));
vi.mock("../../api/webinars", async (original) => ({ ...(await original<typeof import("../../api/webinars")>()), webinarsApi: api }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { ExternalPresenters } = await import("./ExternalPresenters");
const show = () => render(<QueryClientProvider client={new QueryClient()}><ExternalPresenters meetingId="m1" /></QueryClientProvider>);
const sam = { id: "p1", name: "Sam", email: "sam@ext.test", link: "https://chat/webinar/1?t=a" };

describe("external presenters (T-864)", () => {
  it("adds one by name and address, copies and reloads their link, and removes them", async () => {
    api.externalPresenters.mockResolvedValue([]);
    api.addExternalPresenter.mockResolvedValue(sam);
    api.renewExternalPresenterLink.mockResolvedValue({ ...sam, link: "https://chat/webinar/1?t=b" });
    api.removeExternalPresenter.mockResolvedValue(undefined);
    const writeText = vi.fn(() => Promise.resolve());
    Object.assign(navigator, { clipboard: { writeText } });
    vi.spyOn(window, "confirm").mockReturnValue(true);
    show();
    const box = await screen.findByRole("group", { name: "External presenters" });
    fireEvent.change(within(box).getByLabelText("Name"), { target: { value: "Sam" } });
    fireEvent.change(within(box).getByLabelText("Email"), { target: { value: "sam@ext.test" } });
    fireEvent.click(within(box).getByRole("button", { name: "Save and send invite" }));
    await waitFor(() => expect(api.addExternalPresenter).toHaveBeenCalledWith("m1", "Sam", "sam@ext.test"));
    expect((await within(box).findByText("sam@ext.test"))).toBeTruthy();
    fireEvent.click(within(box).getByRole("button", { name: "Copy link" }));
    await waitFor(() => expect(writeText).toHaveBeenCalledWith("https://chat/webinar/1?t=a"));
    fireEvent.click(within(box).getByRole("button", { name: "Reload link" }));
    await waitFor(() => expect(api.renewExternalPresenterLink).toHaveBeenCalledWith("m1", "p1"));
    fireEvent.click(within(box).getByRole("button", { name: "Copy link" }));
    await waitFor(() => expect(writeText).toHaveBeenLastCalledWith("https://chat/webinar/1?t=b"));
    fireEvent.click(within(box).getByRole("button", { name: "Remove" }));
    await waitFor(() => expect(api.removeExternalPresenter).toHaveBeenCalledWith("m1", "p1"));
    await waitFor(() => expect(within(box).queryByText("sam@ext.test")).toBeNull());
  });

  it("stops taking more at twenty", async () => {
    api.externalPresenters.mockResolvedValue(Array.from({ length: 20 }, (_, i) => ({ ...sam, id: `p${i}`, email: `p${i}@ext.test` })));
    show();
    expect(await screen.findByText("This webinar has 20 external presenters, the most it can have.")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Save and send invite" })).toBeNull();
  });
});
