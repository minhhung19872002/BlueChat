import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const api = { list: vi.fn(), add: vi.fn(), update: vi.fn(), remove: vi.fn() };
const people = vi.fn();
vi.mock("../../api/desks", async (original) => ({ ...(await original<typeof import("../../api/desks")>()), desksApi: api }));
vi.mock("../../api/client", async (original) => ({ ...(await original<typeof import("../../api/client")>()), api: { people: (q: string) => people(q) } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { DesksAdmin } = await import("./DesksAdmin");
const show = (canEdit = true) => render(<QueryClientProvider client={new QueryClient()}><DesksAdmin canEdit={canEdit} /></QueryClientProvider>);
const a1 = { id: "a1", name: "A1", building: "Tower A", floor: "1", section: null, features: "Two screens", mode: 0, assignedTo: null, assignedName: null, seats: 1, free: null };

describe("desks admin (T-1047)", () => {
  it("adds desks one after another in the same place, and assigns one to a person", async () => {
    api.list.mockResolvedValue([a1]);
    api.add.mockResolvedValue(a1);
    api.update.mockResolvedValue(a1);
    people.mockResolvedValue([{ userId: "ann", displayName: "Ann", email: null }]);
    show();
    expect(await screen.findByText("Tower A · 1 · Two screens · Can be reserved")).toBeTruthy();
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: " A2 " } });
    fireEvent.change(screen.getByLabelText("Building"), { target: { value: "Tower A" } });
    fireEvent.change(screen.getByLabelText("Seats"), { target: { value: "4" } });
    fireEvent.click(screen.getByRole("button", { name: "Add desk" }));
    await waitFor(() => expect(api.add).toHaveBeenCalledWith({ name: "A2", building: "Tower A", floor: null, section: null, features: null, mode: 0, assignedTo: null, seats: 4 }));
    await waitFor(() => expect((screen.getByLabelText("Name") as HTMLInputElement).value).toBe(""));
    expect((screen.getByLabelText("Building") as HTMLInputElement).value).toBe("Tower A");
    fireEvent.click(screen.getByRole("button", { name: "Edit A1" }));
    fireEvent.change(screen.getByLabelText("How it is used"), { target: { value: "2" } });
    expect((screen.getByRole("button", { name: "Save" }) as HTMLButtonElement).disabled).toBe(true);
    fireEvent.change(screen.getByLabelText("Whose desk it is"), { target: { value: "ann" } });
    fireEvent.click(await screen.findByRole("button", { name: "Ann" }));
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(api.update).toHaveBeenCalledWith("a1", { name: "A1", building: "Tower A", floor: "1", section: null, features: "Two screens", mode: 2, assignedTo: "ann", seats: 1 }));
  });

  it("only lists desks for someone who cannot edit policies", async () => {
    api.list.mockResolvedValue([a1]);
    show(false);
    expect(await screen.findByText("A1")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Add desk" })).toBeNull();
  });
});
