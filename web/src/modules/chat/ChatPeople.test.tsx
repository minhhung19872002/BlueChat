import { within, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { Person } from "../../api/types";

vi.mock("../../api/client", () => ({
  ApiError: class ApiError extends Error {
    constructor(public readonly status: number, public readonly code: string, public readonly title: string) { super(code); }
  },
}));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
const { emojiImage, illustrationImage } = vi.hoisted(() => ({ emojiImage: vi.fn(), illustrationImage: vi.fn() }));
vi.mock("./emojiImage", () => ({ emojiImage, illustrationImage }));
const session = vi.hoisted(() => ({ me: {} as { deleteChat?: boolean } }));
vi.mock("../../store/session", () => ({ useSession: (pick: (s: typeof session) => unknown) => pick(session) }));
afterEach(cleanup);

const { ApiError } = await import("../../api/client");
const { MembersPanel, NewChatPanel } = await import("./ChatPeople");

const ann: Person = { userId: "a", displayName: "Ann", email: "ann@x.test", isGuest: false };
const bob: Person = { userId: "b", displayName: "Bob", email: null, isGuest: false };
const search = vi.fn(async (query: string) => [ann, bob].filter((person) => person.displayName.toLowerCase().includes(query.toLowerCase())));

describe("people panels", () => {
  it("opens a one-to-one chat for one person and a group chat for more, named or not (T-938)", async () => {
    const onCreate = vi.fn().mockResolvedValue(undefined);
    render(<NewChatPanel search={search} onCreate={onCreate} onClose={vi.fn()} />);
    fireEvent.change(screen.getByRole("textbox", { name: "people.search" }), { target: { value: "an" } });
    fireEvent.click(await screen.findByRole("button", { name: /Ann/ }));
    expect(screen.getByRole("button", { name: "people.openChat" })).toBeTruthy();

    fireEvent.change(screen.getByRole("textbox", { name: "people.search" }), { target: { value: "bo" } });
    fireEvent.click(await screen.findByRole("button", { name: /Bob/ }));
    const create = screen.getByRole("button", { name: "people.createGroup" }) as HTMLButtonElement;
    expect(create.disabled).toBe(false);
    fireEvent.click(create);
    await waitFor(() => expect(onCreate).toHaveBeenLastCalledWith([ann, bob], ""));
    fireEvent.change(screen.getByRole("textbox", { name: "people.groupName" }), { target: { value: " Team " } });
    fireEvent.click(create);
    await waitFor(() => expect(onCreate).toHaveBeenLastCalledWith([ann, bob], "Team"));
  });

  it("makes one group however often it is asked while the server answers (BUG-183)", async () => {
    let answer: () => void = () => undefined;
    const onCreate = vi.fn().mockImplementation(() => new Promise<void>((resolve) => { answer = resolve; }));
    render(<NewChatPanel search={search} onCreate={onCreate} onClose={vi.fn()} />);
    for (const [query, who] of [["an", /Ann/], ["bo", /Bob/]] as const) {
      fireEvent.change(screen.getByRole("textbox", { name: "people.search" }), { target: { value: query } });
      fireEvent.click(await screen.findByRole("button", { name: who }));
    }
    const name = screen.getByRole("textbox", { name: "people.groupName" }) as HTMLInputElement;
    fireEvent.keyDown(name, { key: "Enter" });
    fireEvent.keyDown(name, { key: "Enter" });
    const button = screen.getByRole("button", { name: "people.createGroup" }) as HTMLButtonElement;
    expect([onCreate.mock.calls.length, button.disabled, name.readOnly]).toEqual([1, true, true]);
    answer();
    await waitFor(() => expect(button.disabled).toBe(false));
  });

  it("chooses people and opens the chat with the keyboard alone (T-935)", async () => {
    const onCreate = vi.fn().mockResolvedValue(undefined);
    const both = vi.fn(async (query: string) => query === "b" ? [bob] : [bob, ann]);
    render(<NewChatPanel search={both} onCreate={onCreate} onClose={vi.fn()} />);
    const field = screen.getByRole("textbox", { name: "people.search" });
    expect(document.activeElement).toBe(field);
    fireEvent.change(field, { target: { value: "b" } });
    await screen.findByRole("option", { name: /Bob/ });
    fireEvent.keyDown(field, { key: "Enter" });
    expect(document.activeElement).toBe(field);
    fireEvent.keyDown(field, { key: "Backspace" });
    fireEvent.keyDown(field, { key: "Enter" });
    expect(onCreate).not.toHaveBeenCalled(); // no one chosen

    // Two found: the arrow goes to the second one.
    fireEvent.change(field, { target: { value: "n" } });
    fireEvent.keyDown(field, { key: "Enter" });
    expect(screen.queryByRole("list", { name: "people.chosen" })).toBeNull(); // not searched yet
    await screen.findByRole("option", { name: /Ann/ });
    fireEvent.keyDown(field, { key: "ArrowDown" });
    expect(screen.getByRole("option", { name: /Ann/ }).getAttribute("aria-selected")).toBe("true");
    fireEvent.keyDown(field, { key: "Enter" });
    fireEvent.keyDown(field, { key: "Enter" });
    await waitFor(() => expect(onCreate).toHaveBeenCalledWith([ann], ""));
  });

  it("adds everyone in a tag picked in the To field (T-036)", async () => {
    const onCreate = vi.fn().mockResolvedValue(undefined);
    const cat: Person = { userId: "c", displayName: "Cat", email: null, isGuest: false };
    const searchTags = vi.fn().mockResolvedValue([{ id: "t1", name: "Designers", place: "Product", people: [ann, cat] }]);
    render(<NewChatPanel search={search} searchTags={searchTags} onCreate={onCreate} onClose={vi.fn()} />);
    fireEvent.change(screen.getByRole("textbox", { name: "people.search" }), { target: { value: "an" } });
    fireEvent.click(await screen.findByRole("button", { name: /Ann/ }));
    fireEvent.change(screen.getByRole("textbox", { name: "people.search" }), { target: { value: "des" } });
    fireEvent.click(await screen.findByText("people.tag"));
    expect(searchTags).toHaveBeenCalledWith("des");
    fireEvent.change(screen.getByRole("textbox", { name: "people.groupName" }), { target: { value: "Design" } });
    fireEvent.click(screen.getByRole("button", { name: "people.createGroup" }));
    // Ann was already chosen: she is not added twice.
    await waitFor(() => expect(onCreate).toHaveBeenCalledWith([ann, cat], "Design"));
  });

  it("adds a directory group's people, at most 250 recipients (T-635)", async () => {
    const onCreate = vi.fn().mockResolvedValue(undefined);
    const many: Person[] = Array.from({ length: 260 }, (_, index) => ({ userId: `u${index}`, displayName: `Person ${index}`, email: null, isGuest: false }));
    const searchTags = vi.fn().mockResolvedValue([{ id: "group:g1", name: "Everyone", place: "", people: many, group: true }]);
    render(<NewChatPanel search={vi.fn().mockResolvedValue([])} searchTags={searchTags} onCreate={onCreate} onClose={vi.fn()} />);
    fireEvent.change(screen.getByRole("textbox", { name: "people.search" }), { target: { value: "every" } });
    fireEvent.click(await screen.findByText("people.directoryGroup"));
    fireEvent.change(screen.getByRole("textbox", { name: "people.groupName" }), { target: { value: "All" } });
    fireEvent.click(screen.getByRole("button", { name: "people.createGroup" }));
    await waitFor(() => expect(onCreate).toHaveBeenCalled());
    expect(onCreate.mock.calls[0]![0]).toHaveLength(250);
  });

  it("adds people with a history choice, cannot remove oneself and shows the server's reason on failure", async () => {
    const onAdd = vi.fn().mockResolvedValue(undefined);
    const onRemove = vi.fn().mockRejectedValue(new ApiError(403, "policy_denied", "Not allowed by policy"));
    render(<MembersPanel title="Team" members={[{ userId: "me", displayName: "Me", self: true }, { userId: "b", displayName: "Bob", self: false }]}
      search={search} onAdd={onAdd} onRemove={onRemove} onRename={vi.fn()} onLeave={vi.fn()} onClose={vi.fn()} />);
    expect(screen.getAllByRole("button", { name: "people.removeMember" })).toHaveLength(1);

    fireEvent.change(screen.getByRole("textbox", { name: "people.search" }), { target: { value: "a" } });
    fireEvent.click(await screen.findByRole("button", { name: /Ann/ }));
    expect(screen.queryByRole("button", { name: /Bob/ })).toBeNull();
    fireEvent.click(screen.getByRole("radio", { name: /people.historyDays/ }));
    fireEvent.change(screen.getByRole("spinbutton", { name: "people.days" }), { target: { value: "3" } });
    fireEvent.click(screen.getByRole("button", { name: "people.addButton" }));
    await waitFor(() => expect(onAdd).toHaveBeenCalledWith([ann], "days", 3));

    fireEvent.click(screen.getByRole("button", { name: "people.removeMember" }));
    expect((await screen.findByRole("alert")).textContent).toBe("Not allowed by policy");
  });

  it("offers no remove action when the messaging policy does not allow it (BUG-097)", () => {
    render(<MembersPanel title="Team" members={[{ userId: "me", displayName: "Me", self: true }, { userId: "b", displayName: "Bob", self: false }]}
      search={search} onAdd={vi.fn()} onRename={vi.fn()} onLeave={vi.fn()} onClose={vi.fn()} />);
    expect(screen.getByText("Bob")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "people.removeMember" })).toBeNull();
  });

  it("adds someone of another organisation by address and shows the server's reason when a second organisation is refused (T-239)", async () => {
    const onAddExternal = vi.fn()
      .mockResolvedValueOnce(undefined)
      .mockRejectedValueOnce(new ApiError(400, "external_group_one_organisation", "One other organisation per group chat"));
    render(<MembersPanel title="Team" members={[{ userId: "me", displayName: "Me", self: true }]}
      search={search} onAdd={vi.fn()} onAddExternal={onAddExternal} onRename={vi.fn()} onLeave={vi.fn()} onClose={vi.fn()} />);
    const input = screen.getByLabelText("people.externalAddress") as HTMLInputElement;
    const add = screen.getByRole("button", { name: "people.addExternal" }) as HTMLButtonElement;
    expect(add.disabled).toBe(true);
    fireEvent.change(input, { target: { value: " ben@south.test " } });
    fireEvent.click(add);
    await waitFor(() => expect(onAddExternal).toHaveBeenCalledWith("ben@south.test"));
    await waitFor(() => expect(input.value).toBe(""));
    fireEvent.change(input, { target: { value: "eve@east.test" } });
    fireEvent.click(add);
    expect((await screen.findByRole("alert")).textContent).toBe("One other organisation per group chat");
  });

  it("offers no history removal when my messaging policy keeps chats (T-629)", () => {
    session.me = { deleteChat: false };
    render(<MembersPanel title="Team" members={[]} search={search} onAdd={vi.fn()} onRename={vi.fn()} onLeave={vi.fn()} onClose={vi.fn()} />);
    fireEvent.click(screen.getByRole("button", { name: "people.leave" }));
    expect(screen.queryByLabelText("people.leaveRemoveHistory")).toBeNull();
    session.me = {};
  });

  it("asks before leaving, with the choice to remove the chat history from my lists (T-588)", async () => {
    const onLeave = vi.fn().mockResolvedValue(undefined);
    render(<MembersPanel title="Team" members={[]} search={search} onAdd={vi.fn()} onRename={vi.fn()} onLeave={onLeave} onClose={vi.fn()} />);
    fireEvent.click(screen.getByRole("button", { name: "people.leave" }));
    expect(onLeave).not.toHaveBeenCalled();
    fireEvent.click(screen.getByLabelText("people.leaveRemoveHistory"));
    fireEvent.click(screen.getByRole("button", { name: "people.leaveConfirm" }));
    await waitFor(() => expect(onLeave).toHaveBeenCalledWith(true));
  });

  it("offers no address field where adding other organisations is not offered", () => {
    render(<MembersPanel title="Team" members={[]} search={search} onAdd={vi.fn()} onRename={vi.fn()} onLeave={vi.fn()} onClose={vi.fn()} />);
    expect(screen.queryByLabelText("people.externalAddress")).toBeNull();
  });

  it("uses a chosen emoji as the group image", async () => {
    const file = new File(["png"], "chat-emoji.png", { type: "image/png" });
    emojiImage.mockResolvedValue(file);
    const onImage = vi.fn().mockResolvedValue(undefined);
    render(<MembersPanel title="Team" members={[]} search={vi.fn().mockResolvedValue([])} onAdd={vi.fn()} onRemove={vi.fn()} onRename={vi.fn()}
      onLeave={vi.fn()} onClose={vi.fn()} onImage={onImage} />);
    fireEvent.click(screen.getByRole("button", { name: "people.imageEmoji" }));
    fireEvent.click(await screen.findByRole("button", { name: "grinning face" }));
    await waitFor(() => expect(onImage).toHaveBeenCalledWith(file));
    expect(emojiImage.mock.calls[0]![0]).toBe("😀");
  });

  it("uses one of BlueChat's illustrations as the group image (T-004)", async () => {
    const file = new File(["png"], "chat-illustration.png", { type: "image/png" });
    illustrationImage.mockResolvedValue(file);
    const onImage = vi.fn().mockResolvedValue(undefined);
    render(<MembersPanel title="Team" members={[]} search={vi.fn().mockResolvedValue([])} onAdd={vi.fn()} onRemove={vi.fn()} onRename={vi.fn()}
      onLeave={vi.fn()} onClose={vi.fn()} onImage={onImage} />);
    fireEvent.click(screen.getByRole("button", { name: "people.imageIllustration" }));
    fireEvent.click(screen.getAllByRole("button", { name: "people.illustration" })[0]!);
    await waitFor(() => expect(onImage).toHaveBeenCalledWith(file));
    expect(illustrationImage.mock.calls[0]![0]).toBe(1);
    expect((illustrationImage.mock.calls[0]![1] as Element).tagName.toLowerCase()).toBe("svg");
  });

  it("opens a chat with someone of another organisation by full address and shows why it was refused (D88)", async () => {
    const onExternal = vi.fn().mockRejectedValueOnce(new (await import("../../api/client")).ApiError(403, "external_access_blocked", "Not allowed"))
      .mockResolvedValue(undefined);
    render(<NewChatPanel search={vi.fn().mockResolvedValue([])} onCreate={vi.fn()} onClose={vi.fn()} onExternal={onExternal} />);
    const form = screen.getByRole("form", { name: "people.external" });
    const input = within(form).getByLabelText("people.external");
    const open = within(form).getByRole("button", { name: "people.openChat" });
    fireEvent.change(input, { target: { value: "ben@south" } });
    expect((open as HTMLButtonElement).disabled).toBe(true);
    fireEvent.change(input, { target: { value: " ben@south.test " } });
    fireEvent.click(open);
    expect(await screen.findByRole("alert")).toHaveProperty("textContent", "Not allowed");
    fireEvent.click(open);
    await waitFor(() => expect(onExternal).toHaveBeenLastCalledWith("ben@south.test"));
  });
});
