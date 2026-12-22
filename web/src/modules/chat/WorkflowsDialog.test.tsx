import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const api = { mine: vi.fn(), create: vi.fn(), update: vi.fn(), setEnabled: vi.fn(), remove: vi.fn(), setCoOwners: vi.fn() };
vi.mock("../../api/workflows", () => ({ workflowsApi: api }));
vi.mock("../../api/client", async (original) => ({ ...(await original<object>()), api: { people: () => Promise.resolve([]), selfConversation: () => Promise.resolve({ id: "self", title: null }) } }));
vi.mock("./ChatPeople", () => ({ PeoplePicker: ({ chosen, onChange }: { chosen: object[]; onChange: (people: object[]) => void }) =>
  <button type="button" onClick={() => onChange([...chosen, { userId: "ben", displayName: "Ben" }])}>add Ben</button> }));
vi.mock("./EmojiPicker", () => ({ EmojiPicker: ({ onPick }: { onPick: (emoji: string) => void }) => <><input aria-label="find" /><button type="button" onClick={() => onPick("📌")}>pick</button></> }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { WorkflowsDialog } = await import("./WorkflowsDialog");
const { useSession } = await import("../../store/session");
const item = { id: "w1", name: "Standup", text: "What is on today?", weekdays: 0b0000101, dayOfMonth: null, minuteOfDay: 545, timeZone: "Asia/Ho_Chi_Minh",
  conversationId: "c1", teamId: null, channelId: null, enabled: true, nextRunAt: "2026-12-23T02:05:00Z", lastRunAt: null, lastRunFailed: false,
  start: 0, emoji: null, keywords: null, firstOnly: false, anyone: false, forwardConversationId: null, forwardTeamId: null, forwardChannelId: null,
  ownerId: "me", ownerName: "Me", coOwners: [] as { userId: string; displayName: string }[] };
const show = () => render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
  <WorkflowsDialog target={{ conversationId: "c1" }} places={[{ id: "c1", title: "Here" }, { id: "channel:t1:k1", title: "# Desk · Ops" }]} onClose={() => undefined} /></QueryClientProvider>);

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

  it("forwards a message when a chosen emoji is added, and says so in the list (T-912)", async () => {
    api.mine.mockResolvedValue([{ ...item, name: "Keep", text: "", start: 1, emoji: "📌", nextRunAt: null, forwardConversationId: "self" }]);
    api.create.mockResolvedValue({});
    show();
    expect(await screen.findByText("When I react with 📌 → forwards it to my own chat")).toBeTruthy();
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Desk" } });
    fireEvent.change(screen.getByLabelText("Starts when"), { target: { value: "1" } });
    expect(screen.queryByLabelText("Time")).toBeNull();
    const then = screen.getByLabelText("Then");
    expect(Array.from(then.querySelectorAll("option")).map((option) => option.textContent)).toEqual(["Reply to the message", "Forward the message to my own chat", "Forward the message to # Desk · Ops"]);
    fireEvent.change(then, { target: { value: "channel:t1:k1" } });
    expect(screen.getByRole<HTMLButtonElement>("button", { name: "Create workflow" }).disabled).toBe(true);
    fireEvent.click(screen.getByRole("button", { name: "Emoji" }));
    expect(fireEvent.keyDown(screen.getByLabelText("find"), { key: "Enter" })).toBe(false);
    fireEvent.click(screen.getByRole("button", { name: "pick" }));
    fireEvent.change(screen.getByLabelText("Who can start it"), { target: { value: "anyone" } });
    fireEvent.change(screen.getByLabelText("How often"), { target: { value: "first" } });
    fireEvent.click(screen.getByRole("button", { name: "Create workflow" }));
    await waitFor(() => expect(api.create).toHaveBeenCalledWith({ conversationId: "c1" }, expect.objectContaining({ name: "Desk", text: "", start: 1, emoji: "📌",
      anyone: true, firstOnly: true, forwardConversationId: null, forwardTeamId: "t1", forwardChannelId: "k1" })));
  });

  it("answers a new message that has a keyword (T-913)", async () => {
    api.mine.mockResolvedValue([{ ...item, name: "Leave", text: "See the wiki", start: 2, keywords: "leave, holiday", anyone: true, nextRunAt: null }]);
    api.create.mockResolvedValue({});
    show();
    expect(await screen.findByText("When a message has: leave, holiday → replies to the message")).toBeTruthy();
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Desk" } });
    fireEvent.change(screen.getByLabelText("Message"), { target: { value: "Call 100" } });
    fireEvent.change(screen.getByLabelText("Starts when"), { target: { value: "2" } });
    fireEvent.change(screen.getByLabelText("Keywords"), { target: { value: " , " } });
    expect(screen.getByRole<HTMLButtonElement>("button", { name: "Create workflow" }).disabled).toBe(true);
    expect(screen.queryByLabelText("How often")).toBeNull();
    fireEvent.change(screen.getByLabelText("Keywords"), { target: { value: "printer, outage" } });
    fireEvent.click(screen.getByRole("button", { name: "Create workflow" }));
    await waitFor(() => expect(api.create).toHaveBeenCalledWith({ conversationId: "c1" }, expect.objectContaining({ start: 2, keywords: "printer, outage", text: "Call 100", anyone: false })));
  });

  it("makes one that is run from a message, with nothing else to choose (T-914)", async () => {
    api.mine.mockResolvedValue([]);
    api.create.mockResolvedValue({});
    show();
    fireEvent.change(await screen.findByLabelText("Name"), { target: { value: "Form" } });
    fireEvent.change(screen.getByLabelText("Message"), { target: { value: "See the wiki" } });
    fireEvent.change(screen.getByLabelText("Starts when"), { target: { value: "3" } });
    expect(screen.queryByLabelText("Who can start it")).toBeNull();
    expect(screen.queryByLabelText("Keywords")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Create workflow" }));
    await waitFor(() => expect(api.create).toHaveBeenCalledWith({ conversationId: "c1" }, expect.objectContaining({ start: 3, text: "See the wiki" })));
  });

  it("starts from a template (T-915)", async () => {
    api.mine.mockResolvedValue([]);
    api.create.mockResolvedValue({});
    show();
    await screen.findByRole("option", { name: "Keep for later with 📌" });
    fireEvent.change(screen.getByLabelText("Template"), { target: { value: "leave" } });
    expect(screen.getByLabelText<HTMLInputElement>("Keywords").value).toBe("leave, day off");
    fireEvent.change(screen.getByLabelText("Template"), { target: { value: "todo" } });
    fireEvent.click(screen.getByRole("button", { name: "Create workflow" }));
    await waitFor(() => expect(api.create).toHaveBeenCalledWith({ conversationId: "c1" }, expect.objectContaining({ start: 1, emoji: "📌", keywords: null, text: "", forwardConversationId: "self" })));
  });

  it("shares a workflow with co-owners, and says whose name it posts in (T-916)", async () => {
    useSession.setState({ me: { userId: "me" } as never });
    api.mine.mockResolvedValue([{ ...item, ownerId: "ann", ownerName: "Ann", coOwners: [{ userId: "me", displayName: "Me" }] }]);
    api.setCoOwners.mockResolvedValue({});
    show();
    expect(await screen.findByText("Posts in Ann’s name")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Edit" }));
    expect(screen.getByRole("note").textContent).toContain("Once you save, it posts in yours");
    fireEvent.click(screen.getByRole("button", { name: "Co-owners" }));
    fireEvent.click(screen.getByRole("button", { name: "add Ben" }));
    await waitFor(() => expect(api.setCoOwners).toHaveBeenCalledWith(item.id, ["me", "ben"]));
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
