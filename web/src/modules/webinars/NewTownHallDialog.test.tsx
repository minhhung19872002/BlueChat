import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const meetings = { bookableRooms: vi.fn(), setRoom: vi.fn() };
const townHalls = { create: vi.fn() };
vi.mock("../../api/meetings", () => ({ meetingsApi: meetings }));
vi.mock("../../api/townhalls", () => ({ townHallsApi: townHalls }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { NewTownHallDialog } = await import("./NewTownHallDialog");

describe("a room for a town hall (T-523)", () => {
  it("shows each room free or busy at the event's time, blocks a busy one and books the chosen one", async () => {
    meetings.bookableRooms.mockResolvedValue([
      { id: "hall", name: "Main hall", building: null, capacity: 200, available: true },
      { id: "atrium", name: "Atrium", building: null, capacity: 80, available: false },
    ]);
    townHalls.create.mockResolvedValue({ id: "th1", title: "All hands", joinCode: "123" });
    meetings.setRoom.mockResolvedValue({ id: "th1", title: "All hands", joinCode: "123", roomName: "Main hall" });
    const created = vi.fn();
    render(<QueryClientProvider client={new QueryClient()}>
      <NewTownHallDialog day={new Date("2027-03-01T00:00:00Z")} timeZone="UTC" onClose={() => undefined} onCreated={created} />
    </QueryClientProvider>);
    expect((await screen.findByRole<HTMLOptionElement>("option", { name: /Atrium.*busy/ })).disabled).toBe(true);
    expect(meetings.bookableRooms).toHaveBeenCalledWith("2027-03-01T10:00:00.000Z", "2027-03-01T11:00:00.000Z");
    fireEvent.change(screen.getByLabelText(/^Title/), { target: { value: "All hands" } });
    fireEvent.change(screen.getByLabelText("Room"), { target: { value: "hall" } });
    fireEvent.click(screen.getByRole("button", { name: "Schedule" }));
    await waitFor(() => expect(meetings.setRoom).toHaveBeenCalledWith("th1", "hall"));
    expect(created).toHaveBeenCalledWith(expect.objectContaining({ roomName: "Main hall" }));
  });
});

describe("keyboard shortcuts in the town hall form (T-846)", () => {
  it("schedules with Ctrl+S once there is a title, and Esc asks before discarding what was typed", async () => {
    meetings.bookableRooms.mockResolvedValue([]);
    townHalls.create.mockResolvedValue({ id: "th2", title: "Q&A", joinCode: "9" });
    const onClose = vi.fn();
    render(<QueryClientProvider client={new QueryClient()}>
      <NewTownHallDialog day={new Date("2027-03-01T00:00:00Z")} timeZone="UTC" onClose={onClose} onCreated={vi.fn()} />
    </QueryClientProvider>);
    await waitFor(() => expect(meetings.bookableRooms).toHaveBeenCalled());
    fireEvent.keyDown(window, { key: "s", code: "KeyS", ctrlKey: true });
    expect(townHalls.create).not.toHaveBeenCalled();
    fireEvent.change(screen.getByLabelText(/^Title/), { target: { value: "Q&A" } });
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(false);
    fireEvent.keyDown(window, { key: "Escape" });
    expect(confirm).toHaveBeenCalled();
    expect(onClose).not.toHaveBeenCalled();
    confirm.mockRestore();
    fireEvent.keyDown(window, { key: "s", code: "KeyS", ctrlKey: true });
    await waitFor(() => expect(townHalls.create).toHaveBeenCalled());
  });
});
