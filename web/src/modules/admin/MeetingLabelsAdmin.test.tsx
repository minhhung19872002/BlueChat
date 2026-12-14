import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const api = { list: vi.fn(), create: vi.fn(), remove: vi.fn(), applied: vi.fn() };
vi.mock("../../api/meetingLabels", async (original) => ({ ...(await original<typeof import("../../api/meetingLabels")>()), meetingLabelsApi: api }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { MeetingLabelsAdmin } = await import("./MeetingLabelsAdmin");
const show = (canEdit = true) => render(<QueryClientProvider client={new QueryClient()}><MeetingLabelsAdmin canEdit={canEdit} /></QueryClientProvider>);

describe("sensitivity labels admin (T-607)", () => {
  it("adds a label with the options it sets and deletes one after confirming", async () => {
    api.list.mockResolvedValue([{ id: "l1", name: "Confidential", description: "Inside only", default: true,
      settings: { lobbyBypass: "Organizers", preventCopying: true } }]);
    api.create.mockResolvedValue({ id: "l2", name: "Board", description: null, default: false, settings: {} });
    api.remove.mockResolvedValue(undefined);
    show();
    const item = await screen.findByRole("listitem", { name: "Confidential" });
    expect(within(item).getByText(/Default for new meetings/)).toBeTruthy();
    expect(within(item).getByText(/Turn off copying/)).toBeTruthy();

    const form = screen.getByRole("form", { name: "Add label" });
    fireEvent.change(within(form).getByLabelText("Name"), { target: { value: " Board " } });
    fireEvent.change(within(form).getByLabelText("Who can record?"), { target: { value: "NoOne" } });
    fireEvent.change(within(form).getByLabelText("Record automatically"), { target: { value: "false" } });
    fireEvent.click(within(form).getByLabelText("Watermark shared content and video"));
    fireEvent.click(within(form).getByRole("button", { name: "Add label" }));
    await waitFor(() => expect(api.create).toHaveBeenCalledWith({ name: "Board", description: null, default: false,
      settings: { recorders: "NoOne", recordAutomatically: false, watermark: true } }));

    const confirm = vi.spyOn(window, "confirm").mockReturnValue(true);
    fireEvent.click(within(item).getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(api.remove).toHaveBeenCalledWith("l1"));
    confirm.mockRestore();
  });
});
