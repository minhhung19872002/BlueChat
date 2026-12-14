import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const api = { bookableRooms: vi.fn(), setRoom: vi.fn() };
vi.mock("../../api/meetings", () => ({ meetingsApi: api }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { MeetingRoomPicker } = await import("./MeetingRoomPicker");
const meeting = { id: "m1", startAt: "2027-03-01T09:00:00.000Z", endAt: "2027-03-01T09:30:00.000Z", roomId: "lotus", roomName: "Lotus" } as never;

describe("changing a meeting's room (T-512)", () => {
  it("asks for rooms at the meeting's time only when opened, and changes or reports a clash", async () => {
    api.bookableRooms.mockResolvedValue([
      { id: "lotus", name: "Lotus", building: null, capacity: null, available: true },
      { id: "orchid", name: "Orchid", building: null, capacity: null, available: true },
      { id: "iris", name: "Iris", building: null, capacity: null, available: false },
    ]);
    const changed = vi.fn();
    const failed = vi.fn();
    render(<QueryClientProvider client={new QueryClient()}><MeetingRoomPicker meeting={meeting} onChanged={changed} onError={failed} /></QueryClientProvider>);
    expect(api.bookableRooms).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Change room" }));
    expect((await screen.findByRole<HTMLOptionElement>("option", { name: /Iris — busy/ })).disabled).toBe(true);
    await waitFor(() => expect(api.bookableRooms).toHaveBeenCalledWith("2027-03-01T09:00:00.000Z", "2027-03-01T09:30:00.000Z", "m1"));

    api.setRoom.mockResolvedValueOnce({ id: "m1", roomId: "orchid", roomName: "Orchid" });
    fireEvent.change(await screen.findByLabelText("Room"), { target: { value: "orchid" } });
    await waitFor(() => expect(changed).toHaveBeenCalled());
    expect(api.setRoom).toHaveBeenCalledWith("m1", "orchid");
  });

  it("says why when the room was taken meanwhile", async () => {
    api.bookableRooms.mockResolvedValue([{ id: "orchid", name: "Orchid", building: null, capacity: null, available: true }]);
    api.setRoom.mockRejectedValue(new Error("Another meeting has booked this room at that time."));
    const failed = vi.fn();
    render(<QueryClientProvider client={new QueryClient()}>
      <MeetingRoomPicker meeting={{ ...(meeting as object), roomId: null, roomName: null } as never} onChanged={() => undefined} onError={failed} />
    </QueryClientProvider>);
    fireEvent.click(screen.getByRole("button", { name: "Add room" }));
    await screen.findByRole("option", { name: /Orchid — available/ });
    fireEvent.change(screen.getByLabelText("Room"), { target: { value: "orchid" } });
    await waitFor(() => expect(failed).toHaveBeenCalledWith("Another meeting has booked this room at that time."));
  });
});
