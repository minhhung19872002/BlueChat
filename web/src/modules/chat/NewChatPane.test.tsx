import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ApiError } from "../../api/errors";
import type { Person } from "../../api/types";
import { forgetNewChat, keptNewChat } from "./newChat";
import { NewChatPane } from "./NewChatPane";

vi.mock("../../api/client", () => ({ api: {} }));
vi.mock("./RichEditor", () => import("./richEditorStub"));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));

const person = (userId: string, displayName: string, email: string | null = null): Person => ({ userId, displayName, email, isGuest: false });
const [ann, bob, cat] = [person("a", "Ann", "ann@x.test"), person("b", "Bob"), person("c", "Cat")];
const search = vi.fn(async (query: string) => [ann, bob, cat].filter((one) => `${one.displayName} ${one.email}`.toLowerCase().includes(query.toLowerCase())));
const onStart = vi.fn();
const onOpen = vi.fn();
const findExisting = vi.fn();
beforeEach(() => {
  onStart.mockReset().mockResolvedValue(undefined);
  onOpen.mockReset().mockResolvedValue(undefined);
  findExisting.mockReset().mockResolvedValue(null);
  forgetNewChat();
});
afterEach(cleanup);

const show = (extra: Partial<Parameters<typeof NewChatPane>[0]> = {}) => render(<NewChatPane search={search} findExisting={findExisting} onOpen={onOpen} onStart={onStart} onClose={vi.fn()} {...extra} />);
const to = () => screen.getByRole("textbox", { name: "people.to" }) as HTMLInputElement;
const box = () => screen.getByRole("textbox", { name: "composer.label" }) as HTMLTextAreaElement;
const pick = async (query: string) => {
  fireEvent.change(to(), { target: { value: query } });
  await screen.findByRole("listbox", { name: "people.results" });
  fireEvent.keyDown(to(), { key: "Enter" });
};
const send = (text: string) => {
  fireEvent.change(box(), { target: { value: text } });
  fireEvent.keyDown(box(), { key: "Enter" });
};

describe("new chat in one step (T-993)", () => {
  it("has To and the message together, and makes nothing before the message is sent", async () => {
    show();
    expect(document.activeElement).toBe(to());
    await pick("ann");
    fireEvent.keyDown(to(), { key: "Enter" });
    expect(document.activeElement).toBe(box());
    expect(onStart).not.toHaveBeenCalled();
    send("Hi Ann");
    await waitFor(() => expect(onStart).toHaveBeenCalledWith([ann], "", expect.objectContaining({ text: "Hi Ann" })));
  });

  it("starts a group, named or not, from several people and tags, each once and at most 250 (T-036, T-635, T-938)", async () => {
    const many = Array.from({ length: 260 }, (_, index) => person(`u${index}`, `Person ${index}`));
    show({ searchTags: async (query) => query === "design" ? [{ id: "t", name: "Design", place: "", people: [ann, cat] }] : query === "every" ? [{ id: "g", name: "Everyone", place: "", people: many, group: true }] : [] });
    await pick("ann");
    expect(screen.queryByRole("textbox", { name: "people.groupName" })).toBeNull();
    await pick("design");
    fireEvent.change(screen.getByRole("textbox", { name: "people.groupName" }), { target: { value: " Team " } });
    send("Hello");
    await waitFor(() => expect(onStart).toHaveBeenLastCalledWith([ann, cat], "Team", expect.anything()));
    await pick("every");
    send("All");
    await waitFor(() => expect(onStart).toHaveBeenCalledTimes(2));
    expect(onStart.mock.calls[1]![0]).toHaveLength(250);
  });

  it("goes to the chat these people have as soon as the message box is reached, with what was typed", async () => {
    findExisting.mockImplementation(async (people: Person[]) => people.length === 1 ? { id: "with-ann", title: "Ann" } : null);
    show();
    fireEvent.change(box(), { target: { value: "Written first" } });
    await pick("ann");
    await screen.findByText(/people.haveChat/);
    expect(onOpen).not.toHaveBeenCalled(); // someone may still be added
    fireEvent.focus(box());
    await waitFor(() => expect(onOpen).toHaveBeenCalledWith("with-ann", expect.objectContaining({ text: "Written first" })));
    expect(onStart).not.toHaveBeenCalled();
  });

  it("says what is missing instead of sending, and keeps the text", async () => {
    show();
    send("To nobody");
    expect(screen.getByRole("alert").textContent).toBe("people.toMissing");
    expect(document.activeElement).toBe(to());
    fireEvent.change(to(), { target: { value: "Zed" } });
    fireEvent.keyDown(box(), { key: "Enter" });
    expect(screen.getByRole("alert").textContent).toBe("people.toUnpicked");
    expect(box().value).toBe("To nobody");
    expect(onStart).not.toHaveBeenCalled();
  });

  it("takes an outside address in the same field, only where offered, and a colleague's address is the colleague (D88)", async () => {
    show({ allowOutside: true });
    await pick("ann@x.test");
    fireEvent.click(screen.getByRole("button", { name: "people.remove" }));
    fireEvent.change(to(), { target: { value: "ben@south" } });
    await waitFor(() => expect(search).toHaveBeenLastCalledWith("ben@south"));
    expect(screen.queryByRole("listbox", { name: "people.results" })).toBeNull();
    await pick("ben@south.test");
    onStart.mockRejectedValueOnce(new ApiError(403, "external_access_blocked", "Not allowed"));
    send("Hi Ben");
    await screen.findByText(/Not allowed/);
    expect(onStart.mock.calls[0]![0]).toMatchObject([{ email: "ben@south.test" }]);
    expect(box().value).toBe("Hi Ben");
    // One colleague and one outsider: the server makes groups of two colleagues or more.
    await pick("bob");
    fireEvent.keyDown(box(), { key: "Enter" });
    expect(await screen.findByText("people.outsideGroup")).toBeTruthy();
    expect(onStart).toHaveBeenCalledTimes(1);
    cleanup();
    forgetNewChat();
    show();
    fireEvent.change(to(), { target: { value: "ben@south.test" } });
    await waitFor(() => expect(search).toHaveBeenLastCalledWith("ben@south.test"));
    expect(screen.queryByRole("listbox", { name: "people.results" })).toBeNull();
  });

  it("sends once however often it is asked while the server answers (BUG-183), and keeps what is written when closed", async () => {
    let answer: () => void = () => undefined;
    onStart.mockImplementation(() => new Promise<void>((resolve) => { answer = resolve; }));
    const { unmount } = show();
    await pick("ann");
    send("One");
    await waitFor(() => expect(screen.getByRole("region", { name: "people.newChat", hidden: true }).hasAttribute("inert")).toBe(true));
    fireEvent.keyDown(box(), { key: "Enter" });
    answer();
    await waitFor(() => expect(screen.getByRole("region", { name: "people.newChat" }).hasAttribute("inert")).toBe(false));
    expect(onStart).toHaveBeenCalledTimes(1);
    fireEvent.change(box(), { target: { value: "Later" } });
    unmount();
    expect(keptNewChat()).toMatchObject({ people: [ann], typed: { text: "Later" } });
    show();
    expect(box().value).toBe("Later");
    expect(screen.getByRole("list", { name: "people.chosen" }).textContent).toContain("Ann");
  });
});
