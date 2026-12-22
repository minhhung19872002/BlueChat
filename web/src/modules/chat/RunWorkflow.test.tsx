import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const api = vi.hoisted(() => ({ all: vi.fn(), run: vi.fn() }));
vi.mock("../../api/workflows", () => ({ workflowsApi: api }));
import { RunWorkflow, WorkflowPlaceContext, type WorkflowPlace } from "./RunWorkflow";

const flow = { id: "w1", name: "Form", text: "See the wiki", start: 3, enabled: true, forwardConversationId: null, forwardChannelId: null };
const show = (place: WorkflowPlace | null) => render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
  <WorkflowPlaceContext.Provider value={place}><RunWorkflow conversationId="p1" messageId="m1" /></WorkflowPlaceContext.Provider></QueryClientProvider>);

describe("running a workflow on a message (T-914)", () => {
  afterEach(() => { cleanup(); vi.resetAllMocks(); });

  it("lists the ones that run from a message, lets the text be changed, and runs once however often it is pressed after a failure", async () => {
    api.all.mockResolvedValue([flow, { ...flow, id: "w2", name: "Off", enabled: false }, { ...flow, id: "w3", name: "Weekly", start: 0 }]);
    api.run.mockRejectedValueOnce(new Error("network")).mockResolvedValue({});
    show({ channel: { teamId: "t1", channelId: "k1" }, onCreate: vi.fn() });
    expect(api.all).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Run a workflow" }));
    fireEvent.click(await screen.findByRole("button", { name: "Form" }));
    expect(screen.queryByText("Weekly")).toBeNull();
    fireEvent.change(screen.getByLabelText("Message"), { target: { value: "Page 3" } });
    fireEvent.click(screen.getByRole("button", { name: "Run" }));
    expect(await screen.findByRole("alert")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Run" }));
    expect((await screen.findByRole("status")).textContent).toContain("Form");
    await waitFor(() => expect(api.run).toHaveBeenCalledTimes(2));
    expect(api.run.mock.calls[0]).toEqual(api.run.mock.calls[1]);
    expect(api.run).toHaveBeenCalledWith("w1", expect.objectContaining({ conversationId: "p1", messageId: "m1", teamId: "t1", channelId: "k1", text: "Page 3" }));
  });

  it("offers to make one when there is none, and is absent where workflows are not allowed", async () => {
    api.all.mockResolvedValue([]);
    const onCreate = vi.fn();
    show({ onCreate });
    fireEvent.click(screen.getByRole("button", { name: "Run a workflow" }));
    expect(await screen.findByText(/no workflow that runs from a message/i)).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "New workflow" }));
    expect(onCreate).toHaveBeenCalled();
    cleanup();
    show(null);
    expect(screen.queryByRole("button")).toBeNull();
  });
});
