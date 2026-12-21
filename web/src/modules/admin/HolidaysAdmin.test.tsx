import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const list = vi.fn();
const add = vi.fn();
const remove = vi.fn();
vi.mock("../../api/holidays", () => ({ holidaysApi: { list: () => list(), add: (...args: unknown[]) => add(...args), remove: (id: string) => remove(id) } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { HolidaysAdmin } = await import("./HolidaysAdmin");
const show = (canEdit: boolean) => render(<QueryClientProvider client={new QueryClient()}><HolidaysAdmin canEdit={canEdit} /></QueryClientProvider>);

describe("holidays admin (T-857)", () => {
  it("lists the holidays, adds one every year by default and deletes one after asking", async () => {
    list.mockResolvedValue([{ id: "h1", name: "New Year", date: "2027-01-01", yearly: true }]);
    add.mockResolvedValue({ id: "h2", name: "Company day", date: "2026-12-24", yearly: true });
    remove.mockResolvedValue(undefined);
    vi.spyOn(window, "confirm").mockReturnValue(true);
    show(true);
    expect((await screen.findByText("New Year")).parentElement?.textContent).toContain("January 1 · Every year");
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: " Company day " } });
    fireEvent.change(screen.getByLabelText("Date"), { target: { value: "2026-12-24" } });
    fireEvent.click(screen.getByRole("button", { name: "Add holiday" }));
    await waitFor(() => expect(add).toHaveBeenCalledWith("Company day", "2026-12-24", true));
    fireEvent.click(screen.getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(remove).toHaveBeenCalledWith("h1"));
  });

  it("shows the list only to admins who cannot edit policies", async () => {
    list.mockResolvedValue([]);
    show(false);
    expect(await screen.findByText("No holidays yet.")).toBeTruthy();
    expect(screen.queryByRole("form", { name: "Add holiday" })).toBeNull();
  });
});
