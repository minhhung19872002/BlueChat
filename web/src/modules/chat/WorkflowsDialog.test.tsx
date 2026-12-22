import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const api = { mine: vi.fn(), create: vi.fn(), update: vi.fn(), setEnabled: vi.fn(), remove: vi.fn() };
vi.mock("../../api/workflows", () => ({ workflowsApi: api }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { WorkflowsDialog } = await import("./WorkflowsDialog");
const item = { id: "w1", name: "Standup", text: "What is on today?", weekdays: 0b0000101, dayOfMonth: null, minuteOfDay: 545, timeZone: "Asia/Ho_Chi_Minh",
  conversationId: "c1", teamId: null, channelId: null, enabled: true, nextRunAt: "2026-12-23T02:05:00Z", lastRunAt: null, lastRunFailed: false };
const show = () => render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
  <WorkflowsDialog target={{ conversationId: "c1" }} onClose={() => undefined} /></QueryClientProvider>);

describe("workflows dialog", () => {
  it("creates a message on chosen weekdays, or on a day of the month (T-911)", async () => {
    api.mine.mockResolvedValue([]);
    api.create.mockResolvedValue({});
    show();
    expect(await screen.findByText("You have no workflows here.")).toBeTruthy();
    const create = () => screen.getByRole<HTMLButtonElement>("button", { name: "Create workflow" });
    expect(create().disabled).toBe(true);
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Weekly" } });
    fireEvent.change(screen.getByLabelText("Message"), { target: { value: "Send your report" } });
    for (const day of ["Mon", "Tue", "Wed", "Thu", "Fri"]) fireEvent.click(screen.getByRole("checkbox", { name: day }));
    expect(create().disabled).toBe(true);
    fireEvent.click(screen.getByRole("checkbox", { name: "Fri" }));
    fireEvent.change(screen.getByLabelText("Time"), { target: { value: "16:30" } });
    fireEvent.click(create());
    await waitFor(() => expect(api.create).toHaveBeenCalledWith({ conversationId: "c1" },
      expect.objectContaining({ name: "Weekly", text: "Send your report", weekdays: 0b0010000, dayOfMonth: null, minuteOfDay: 990 })));
    await waitFor(() => expect(screen.getByLabelText<HTMLInputElement>("Name").value).toBe(""));
    fireEvent.change(screen.getByLabelText("Repeat"), { target: { value: "month" } });
    fireEvent.change(screen.getByLabelText("Day of the month"), { target: { value: "31" } });
    expect(screen.getByText(/last day/)).toBeTruthy();
    expect(screen.queryByRole("checkbox")).toBeNull();
  });

  it("edits, turns off and says when runs were refused (T-911)", async () => {
    api.mine.mockResolvedValue([{ ...item, lastRunFailed: true }]);
    api.update.mockResolvedValue({});
    api.setEnabled.mockResolvedValue({});
    show();
    expect((await screen.findByText(/Mon, Wed/)).textContent).toContain("09:05");
    expect(screen.getByRole("note")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Edit" }));
    fireEvent.change(screen.getByLabelText("Message"), { target: { value: "New words" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(api.update).toHaveBeenCalledWith("w1", expect.objectContaining({ text: "New words", minuteOfDay: 545, weekdays: 0b0000101 })));
    await waitFor(() => expect(screen.getByRole<HTMLButtonElement>("button", { name: "Turn off" }).disabled).toBe(false));
    fireEvent.click(screen.getByRole("button", { name: "Turn off" }));
    expect(api.setEnabled).toHaveBeenCalledWith("w1", false);
  });
});
