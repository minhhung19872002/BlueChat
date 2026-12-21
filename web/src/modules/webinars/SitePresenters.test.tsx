import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const api = vi.hoisted(() => ({ sitePresenters: vi.fn(), saveSitePresenters: vi.fn(), savePresenterBio: vi.fn() }));
const upload = vi.hoisted(() => vi.fn());
vi.mock("../../api/tus", () => ({ uploadFile: (...args: unknown[]) => upload(...args) }));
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
    render(<QueryClientProvider client={new QueryClient()}><SitePresenters meeting={{ id: "m1", conversationId: "c1" }} /></QueryClientProvider>);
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

describe("presenter bios (T-868)", () => {
  it("writes a title and bio with a new photo, and keeps the photo it has", async () => {
    api.sitePresenters.mockResolvedValue([person("Sam", { external: true, photo: true, title: "Lead", bio: "Old" })]);
    api.savePresenterBio.mockResolvedValue([person("Sam", { title: "Head of research", bio: "Sam leads the lab.", photo: true })]);
    upload.mockResolvedValue("f1");
    render(<QueryClientProvider client={new QueryClient()}><SitePresenters meeting={{ id: "m1", conversationId: "c1" }} /></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("button", { name: "Edit bio" }));
    let form = screen.getByRole("form", { name: "Bio of Sam" });
    fireEvent.change(within(form).getByLabelText("Title"), { target: { value: "Head of research" } });
    fireEvent.change(within(form).getByLabelText("Bio"), { target: { value: "Sam leads the lab." } });
    fireEvent.click(within(form).getByRole("button", { name: "Save" }));
    await waitFor(() => expect(api.savePresenterBio).toHaveBeenCalledWith("m1", "Sam",
      { title: "Head of research", bio: "Sam leads the lab.", photoFileId: null, keepPhoto: true }));
    await waitFor(() => expect(screen.queryByRole("form", { name: "Bio of Sam" })).toBeNull());

    fireEvent.click(screen.getByRole("button", { name: "Edit bio" }));
    form = screen.getByRole("form", { name: "Bio of Sam" });
    fireEvent.change(within(form).getByLabelText("Photo"), { target: { files: [new File(["x"], "sam.png", { type: "image/png" })] } });
    await waitFor(() => expect(upload).toHaveBeenCalledWith("c1", expect.any(File)));
    fireEvent.click(within(form).getByRole("button", { name: "Save" }));
    await waitFor(() => expect(api.savePresenterBio).toHaveBeenLastCalledWith("m1", "Sam", expect.objectContaining({ photoFileId: "f1", keepPhoto: false })));
  });
});

