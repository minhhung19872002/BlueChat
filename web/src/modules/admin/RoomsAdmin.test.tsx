import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const api = { bookableRooms: vi.fn(), addRoom: vi.fn(), removeRoom: vi.fn(), setRoomRelease: vi.fn() };
vi.mock("../../api/meetings", () => ({ meetingsApi: api }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { RoomsAdmin } = await import("./RoomsAdmin");
const show = (canEdit = true) => render(<QueryClientProvider client={new QueryClient()}><RoomsAdmin canEdit={canEdit} /></QueryClientProvider>);

describe("meeting rooms admin (T-511)", () => {
  it("adds a room with its building and seats and deletes one after confirming", async () => {
    api.bookableRooms.mockResolvedValue([{ id: "lotus", name: "Lotus", building: "Tower A", capacity: 8 }]);
    api.addRoom.mockResolvedValue({ id: "orchid", name: "Orchid", building: null, capacity: 4 });
    api.removeRoom.mockResolvedValue(undefined);
    show();
    expect(await screen.findByText("Lotus")).toBeTruthy();
    expect(screen.getByText("Tower A · 8 seats")).toBeTruthy();
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: " Orchid " } });
    fireEvent.change(screen.getByLabelText("Seats"), { target: { value: "4" } });
    fireEvent.click(screen.getByRole("button", { name: "Add room" }));
    await waitFor(() => expect(api.addRoom).toHaveBeenCalledWith({ name: "Orchid", building: null, capacity: 4 }));
    vi.spyOn(window, "confirm").mockReturnValue(true);
    fireEvent.click(screen.getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(api.removeRoom).toHaveBeenCalledWith("lotus"));
  });

  it("releases a room when nobody checks in, after the minutes chosen (T-1049)", async () => {
    api.bookableRooms.mockResolvedValue([{ id: "lotus", name: "Lotus", building: null, capacity: null, releaseAfterMinutes: 12 }]);
    api.setRoomRelease.mockResolvedValue({});
    show();
    const after = await screen.findByRole<HTMLSelectElement>("combobox", { name: "If nobody checks in to Lotus" });
    expect(after.value).toBe("12");
    fireEvent.change(after, { target: { value: "10" } });
    await waitFor(() => expect(api.setRoomRelease).toHaveBeenCalledWith("lotus", 10));
    fireEvent.change(after, { target: { value: "" } });
    await waitFor(() => expect(api.setRoomRelease).toHaveBeenLastCalledWith("lotus", null));
  });

  it("only lists rooms for someone who cannot edit policies", async () => {
    api.bookableRooms.mockResolvedValue([{ id: "lotus", name: "Lotus", building: null, capacity: null }]);
    show(false);
    expect(await screen.findByText("Lotus")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Add room" })).toBeNull();
  });
});
