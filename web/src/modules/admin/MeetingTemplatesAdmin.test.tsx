import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const api = { list: vi.fn(), create: vi.fn(), remove: vi.fn() };
const labels = vi.fn();
vi.mock("../../api/meetingTemplates", () => ({ meetingTemplatesApi: api }));
vi.mock("../../api/meetingLabels", () => ({ meetingLabelsApi: { list: () => labels() } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { MeetingTemplatesAdmin } = await import("./MeetingTemplatesAdmin");
const show = (canEdit = true) => render(<QueryClientProvider client={new QueryClient()}><MeetingTemplatesAdmin canEdit={canEdit} /></QueryClientProvider>);

describe("meeting templates admin (T-608)", () => {
  it("makes a template from chosen option values, locked or hidden, and deletes one after confirming", async () => {
    api.list.mockResolvedValue([{ id: "t1", name: "Client call", description: null, values: { lobbyBypass: "Invited" }, locked: ["lobbyBypass"], hidden: [] }]);
    api.create.mockResolvedValue({ id: "t2", name: "Board", description: null, values: {}, locked: [], hidden: [] });
    api.remove.mockResolvedValue(undefined);
    labels.mockResolvedValue([]);
    show();
    const item = await screen.findByRole("listitem", { name: "Client call" });
    expect(within(item).getByText(/Locked/)).toBeTruthy();

    const form = screen.getByRole("form", { name: "Add template" });
    fireEvent.change(within(form).getByLabelText("Name"), { target: { value: "Board" } });
    const chat = within(form).getByRole("row", { name: "Meeting chat" });
    fireEvent.click(within(chat).getByRole("checkbox", { name: "Meeting chat" }));
    fireEvent.change(within(chat).getByLabelText("Value"), { target: { value: "Off" } });
    fireEvent.click(within(chat).getByLabelText("Locked"));
    const reactions = within(form).getByRole("row", { name: /reactions/i });
    fireEvent.click(within(reactions).getAllByRole("checkbox")[0]!);
    fireEvent.click(within(reactions).getByLabelText("Value"));
    fireEvent.click(within(reactions).getByLabelText("Hidden"));
    fireEvent.click(within(form).getByRole("button", { name: "Add template" }));
    await waitFor(() => expect(api.create).toHaveBeenCalledWith({ name: "Board", description: null, values: { chat: "Off", reactions: false },
      locked: ["chat"], hidden: ["reactions"] }));

    const confirm = vi.spyOn(window, "confirm").mockReturnValue(true);
    fireEvent.click(within(item).getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(api.remove).toHaveBeenCalledWith("t1"));
    confirm.mockRestore();
  });
});
