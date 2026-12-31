import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const api = { list: vi.fn(), mine: vi.fn(), reserve: vi.fn(), change: vi.fn(), cancel: vi.fn() };
vi.mock("../../api/desks", async (original) => ({ ...(await original<typeof import("../../api/desks")>()), desksApi: api }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { DeskDialog } = await import("./DeskDialog");
const desk = (id: string, name: string, more: object = {}) => ({ id, name, building: "Tower A", floor: "1", section: null, features: null, mode: 0, assignedTo: null, assignedName: null, seats: 1, free: 1, ...more });
const day = new Date(Date.UTC(2027, 5, 1));
const show = () => render(<QueryClientProvider client={new QueryClient()}><DeskDialog day={day} timeZone="Asia/Ho_Chi_Minh" onClose={vi.fn()} /></QueryClientProvider>);
const names = () => within(screen.getByRole("list", { name: "Desks" })).getAllByRole("listitem").map((li) => li.querySelector("strong")!.textContent);

describe("reserving a desk (T-1047)", () => {
  it("lists desks for the time, those used lately first, and reserves one", async () => {
    api.list.mockResolvedValue([desk("a1", "A1", { free: 0 }), desk("a2", "A2"), desk("a3", "A3"), desk("p", "Pool", { building: "Tower B", floor: "9", seats: 4, free: 3 }),
      desk("a4", "A4", { mode: 2, assignedName: "Ann" })]);
    api.mine.mockResolvedValue([{ id: "old", deskId: "a3", deskName: "A3", building: null, floor: null, section: null, startAt: "2026-01-05T01:00:00Z", endAt: "2026-01-05T02:00:00Z" }]);
    api.reserve.mockResolvedValue({});
    show();
    fireEvent.change(await screen.findByLabelText("From"), { target: { value: "09:00" } });
    fireEvent.change(screen.getByLabelText("To"), { target: { value: "11:30" } });
    await waitFor(() => expect(api.list).toHaveBeenLastCalledWith("2027-06-01T02:00:00.000Z", "2027-06-01T04:30:00.000Z", undefined));
    await waitFor(() => expect(names()).toEqual(["A3", "A2", "Pool", "A1", "A4"]));
    expect(screen.getByText("Free seats: 3 of 4")).toBeTruthy();
    expect(screen.getByText("Assigned to Ann")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Reserve A1" })).toBeNull();
    fireEvent.change(screen.getByLabelText("Building"), { target: { value: "Tower B" } });
    expect(names()).toEqual(["Pool"]);
    fireEvent.click(screen.getByRole("button", { name: "Reserve Pool" }));
    await waitFor(() => expect(api.reserve).toHaveBeenCalledWith("p", "2027-06-01T02:00:00.000Z", "2027-06-01T04:30:00.000Z"));
    expect(await screen.findByText("Pool is reserved for you.")).toBeTruthy();
  });

  it("moves and cancels a reservation of mine", async () => {
    api.list.mockResolvedValue([desk("a1", "A1"), desk("a2", "A2")]);
    api.mine.mockResolvedValue([{ id: "r1", deskId: "a1", deskName: "A1", building: null, floor: null, section: null, startAt: "2027-06-03T02:00:00Z", endAt: "2027-06-03T05:00:00Z" }]);
    api.change.mockResolvedValue({});
    api.cancel.mockResolvedValue({});
    show();
    fireEvent.click(await screen.findByRole("button", { name: "Change the reservation of A1" }));
    expect((screen.getByLabelText("Date") as HTMLInputElement).value).toBe("2027-06-03");
    await waitFor(() => expect(api.list).toHaveBeenLastCalledWith("2027-06-03T02:00:00.000Z", "2027-06-03T05:00:00.000Z", "r1"));
    fireEvent.click(await screen.findByRole("button", { name: "Move to A2" }));
    await waitFor(() => expect(api.change).toHaveBeenCalledWith("r1", "a2", "2027-06-03T02:00:00.000Z", "2027-06-03T05:00:00.000Z"));
    vi.spyOn(window, "confirm").mockReturnValue(true);
    await waitFor(() => expect((screen.getByRole("button", { name: "Cancel the reservation of A1" }) as HTMLButtonElement).disabled).toBe(false));
    fireEvent.click(screen.getByRole("button", { name: "Cancel the reservation of A1" }));
    await waitFor(() => expect(api.cancel).toHaveBeenCalledWith("r1"));
  });

  it("asks for a time that makes sense", async () => {
    api.list.mockResolvedValue([]);
    api.mine.mockResolvedValue([]);
    show();
    fireEvent.change(await screen.findByLabelText("To"), { target: { value: "00:10" } });
    expect(screen.getByRole("alert").textContent).toContain("Choose an end after the start");
  });
});
