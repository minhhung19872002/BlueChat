import { act, within, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ChatWorkspace } from "./ChatWorkspace";
import { useSession } from "../../store/session";

vi.mock("../../api/tus", () => ({ fileObjectUrl: vi.fn() }));
vi.mock("../../api/client", () => ({ api: {}, ApiError: class ApiError extends Error {} }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(cleanup);

describe("chat workspace", () => {
  it("in a meeting chat with copying turned off, says so and stops copying and cutting its messages (T-595)", () => {
    const messages = [{ id: "m", author: "a", text: "the numbers", files: [], own: false }];
    const { container, rerender } = render(<ChatWorkspace conversations={[{ id: "c", title: "Board" }]} selectedId="c" messages={messages} copyOff />);
    expect(screen.getByRole("note").textContent).toBe("chat.copyOff");
    const body = container.querySelector(".bc-chat-thread-body")!;
    expect(body.classList.contains("bc-chat-nocopy")).toBe(true);
    expect(fireEvent.copy(screen.getByText("the numbers"))).toBe(false);
    expect(fireEvent.cut(screen.getByText("the numbers"))).toBe(false);
    rerender(<ChatWorkspace conversations={[{ id: "c", title: "Board" }]} selectedId="c" messages={messages} />);
    expect(screen.queryByRole("note")).toBeNull();
    expect(fireEvent.copy(screen.getByText("the numbers"))).toBe(true);
  });

  it("stays on the newest message while pictures load, until the reader scrolls up (BUG-160)", () => {
    let grow = () => {};
    const watched: Element[] = [];
    vi.stubGlobal("ResizeObserver", class { constructor(done: () => void) { grow = done; } observe(element: Element) { watched.push(element); } disconnect() {} });
    const { container } = render(<ChatWorkspace conversations={[{ id: "c", title: "Board" }]} selectedId="c" messages={[{ id: "m", author: "a", text: "hi", files: [], own: false }]} />);
    const body = container.querySelector(".bc-chat-thread-body") as HTMLElement;
    expect(watched).toContain(body); // the message box taking room below counts too (BUG-172)
    let height = 1000;
    Object.defineProperty(body, "scrollHeight", { get: () => height });
    Object.defineProperty(body, "clientHeight", { get: () => 400 });
    grow();
    expect(body.scrollTop).toBe(1000);
    // The scroll event of that move arrives after the content grew again.
    height = 1600;
    fireEvent.scroll(body);
    grow();
    expect(body.scrollTop).toBe(1600);
    fireEvent.scroll(body);
    body.scrollTop = 300;
    fireEvent.scroll(body);
    height = 2000;
    grow();
    expect(body.scrollTop).toBe(300);
    vi.unstubAllGlobals();
  });

  it("shows one's own new message even while reading older ones, and does not pull the reader back to a message jumped to earlier (BUG-316)", () => {
    const one = { id: "m1", author: "a", text: "one", files: [], own: false };
    const two = { id: "m2", author: "a", text: "two", files: [], own: false };
    const mine = { id: "m3", author: "you", text: "mine", files: [], own: true };
    const chats = [{ id: "c", title: "Board" }];
    const scrolled = vi.fn();
    Element.prototype.scrollIntoView = scrolled;
    try {
      const { container, rerender } = render(<ChatWorkspace conversations={chats} selectedId="c" messages={[one]} focusMessageId="m1" />);
      expect(scrolled).toHaveBeenCalledTimes(1);
      const body = container.querySelector(".bc-chat-thread-body") as HTMLElement;
      Object.defineProperty(body, "scrollHeight", { get: () => 1000 });
      Object.defineProperty(body, "clientHeight", { get: () => 400 });
      body.scrollTop = 500; fireEvent.scroll(body);
      body.scrollTop = 100; fireEvent.scroll(body);
      rerender(<ChatWorkspace conversations={chats} selectedId="c" messages={[one, two]} focusMessageId="m1" />);
      expect(scrolled).toHaveBeenCalledTimes(1);
      expect(body.scrollTop).toBe(100);
      rerender(<ChatWorkspace conversations={chats} selectedId="c" messages={[one, two, mine]} focusMessageId="m1" />);
      expect(body.scrollTop).toBe(1000);
    } finally {
      delete (Element.prototype as { scrollIntoView?: unknown }).scrollIntoView;
    }
  });

  it("says when the reader has scrolled up, and offers the way back to the newest message (BUG-317)", () => {
    const onAtNewest = vi.fn();
    const { container } = render(<ChatWorkspace conversations={[{ id: "c", title: "Board" }]} selectedId="c" onAtNewest={onAtNewest}
      messages={[{ id: "m", author: "a", text: "hi", files: [], own: false }]} />);
    const body = container.querySelector(".bc-chat-thread-body") as HTMLElement;
    Object.defineProperty(body, "scrollHeight", { get: () => 1000 });
    Object.defineProperty(body, "clientHeight", { get: () => 400 });
    expect(onAtNewest).toHaveBeenLastCalledWith(true);
    expect(screen.queryByRole("button", { name: "chat.jumpLatest" })).toBeNull();
    body.scrollTop = 500; fireEvent.scroll(body);
    body.scrollTop = 100; fireEvent.scroll(body);
    expect(onAtNewest).toHaveBeenLastCalledWith(false);
    fireEvent.click(screen.getByRole("button", { name: "chat.jumpLatest" }));
    expect(body.scrollTop).toBe(1000);
    expect(onAtNewest).toHaveBeenLastCalledWith(true);
  });

  it("the open chat's heading does not repeat the list's preview or my own draft (BUG-313)", () => {
    render(<ChatWorkspace conversations={[{ id: "c", title: "Board", subtitle: "Draft: hello" }]} selectedId="c" messages={[]} />);
    expect(screen.getAllByText("Draft: hello")).toHaveLength(1);
  });

  it("explains when conversations are unavailable instead of showing an empty data set", () => {
    render(<ChatWorkspace conversations={[]} selectedId={null} messages={[]} unavailable />);
    expect(screen.getByRole("heading", { name: "chat.unavailableTitle" })).toBeTruthy();
    expect(screen.queryByRole("textbox")).toBeNull();
    expect(screen.queryByRole("button", { name: "composer.send" })).toBeNull();
  });

  it("with chats and channels together, filters to the channels alone or to chats without them", () => {
    render(<ChatWorkspace conversations={[{ id: "a", title: "Alpha" }]} selectedId={null} messages={[]} channelsSection={<p>the channels</p>} />);
    expect(screen.getByText("the channels")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "chat.filter.channels" }));
    expect(screen.getByText("the channels")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Alpha" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "chat.filter.chats" }));
    expect(screen.queryByText("the channels")).toBeNull();
    expect(screen.getByRole("button", { name: "Alpha" })).toBeTruthy();
    cleanup();
    render(<ChatWorkspace conversations={[]} selectedId={null} messages={[]} />);
    expect(screen.queryByRole("button", { name: "chat.filter.channels" })).toBeNull();
  });

  it("answers a chat request from another organisation instead of writing, and offers to unblock (T-239)", () => {
    const onAnswer = vi.fn(); const onSend = vi.fn();
    const { rerender } = render(<ChatWorkspace conversations={[{ id: "x", title: "Ben (External)", externalRequest: "pending" }]} selectedId="x" messages={[]}
      onSend={onSend} onAnswerExternal={onAnswer} />);
    const bar = screen.getByRole("group", { name: "chat.externalRequest.label" });
    expect(screen.getAllByRole("textbox")).toHaveLength(1); // the list filter only: no compose box
    fireEvent.click(within(bar).getByRole("button", { name: "chat.externalRequest.block" }));
    fireEvent.click(within(bar).getByRole("button", { name: "chat.externalRequest.accept" }));
    expect(onAnswer.mock.calls).toEqual([[true], [false]]);
    rerender(<ChatWorkspace conversations={[{ id: "x", title: "Ben (External)", externalRequest: "blocked" }]} selectedId="x" messages={[]}
      onSend={onSend} onAnswerExternal={onAnswer} />);
    fireEvent.click(screen.getByRole("button", { name: "chat.externalRequest.unblock" }));
    expect(onAnswer).toHaveBeenLastCalledWith(false);
  });

  it("calls the open chat with Alt+Shift+A, or with video with Alt+Shift+V (T-390)", () => {
    const onCall = vi.fn();
    const { rerender } = render(<ChatWorkspace conversations={[{ id: "a", title: "Alpha" }]} selectedId="a" messages={[]} onCall={onCall} />);
    fireEvent.keyDown(window, { code: "KeyA", altKey: true, shiftKey: true });
    expect(onCall).toHaveBeenLastCalledWith(false);
    fireEvent.keyDown(window, { code: "KeyV", altKey: true, shiftKey: true });
    expect(onCall).toHaveBeenLastCalledWith(true);
    // No chat open, nobody to call.
    onCall.mockClear();
    rerender(<ChatWorkspace conversations={[{ id: "a", title: "Alpha" }]} selectedId={null} messages={[]} onCall={onCall} />);
    fireEvent.keyDown(window, { code: "KeyA", altKey: true, shiftKey: true });
    expect(onCall).not.toHaveBeenCalled();
  });

  it("shares my screen from the chat's header where the browser can pick a screen (T-477)", () => {
    const onShareScreen = vi.fn();
    const devices = Object.getOwnPropertyDescriptor(navigator, "mediaDevices");
    Object.defineProperty(navigator, "mediaDevices", { value: { getDisplayMedia: vi.fn() }, configurable: true });
    try {
      const { rerender } = render(<ChatWorkspace conversations={[{ id: "a", title: "Alpha" }]} selectedId="a" messages={[]} onCall={vi.fn()} onShareScreen={onShareScreen} />);
      fireEvent.click(screen.getByRole("button", { name: "chat.shareScreen" }));
      expect(onShareScreen).toHaveBeenCalledTimes(1);
      // A browser that cannot pick a screen (most phones) shows no button.
      Object.defineProperty(navigator, "mediaDevices", { value: {}, configurable: true });
      rerender(<ChatWorkspace conversations={[{ id: "a", title: "Alpha" }]} selectedId="a" messages={[]} onCall={vi.fn()} onShareScreen={onShareScreen} />);
      expect(screen.queryByRole("button", { name: "chat.shareScreen" })).toBeNull();
    } finally {
      if (devices) Object.defineProperty(navigator, "mediaDevices", devices);
      else delete (navigator as { mediaDevices?: unknown }).mediaDevices;
    }
  });

  it("moves to the list, the messages, the message box and the newest message with Ctrl+L, M, R and J (T-402)", () => {
    const messages = [1, 2, 3].map((n) => ({ id: `m${n}`, author: "a", text: `Message ${n}`, files: [], own: false }));
    const { container } = render(<ChatWorkspace conversations={[{ id: "a", title: "Alpha" }, { id: "b", title: "Beta" }]} selectedId="b"
      messages={messages} onSend={vi.fn()} />);
    const items = () => [...container.querySelectorAll<HTMLElement>(".bc-chat-thread-body .bc-chat-message")];
    fireEvent.keyDown(window, { code: "KeyL", ctrlKey: true });
    expect(document.activeElement?.textContent).toContain("Beta");
    fireEvent.keyDown(window, { code: "KeyM", ctrlKey: true });
    expect(document.activeElement).toBe(items()[2]);
    items()[0]!.focus();
    fireEvent.keyDown(window, { code: "KeyM", ctrlKey: true });
    expect(document.activeElement).toBe(items()[0]); // stays on the message already in focus
    const reload = fireEvent.keyDown(window, { code: "KeyR", ctrlKey: true });
    expect(reload).toBe(false); // the page does not reload
    expect((document.activeElement as HTMLElement).isContentEditable || document.activeElement?.getAttribute("contenteditable") === "true").toBe(true);
    fireEvent.keyDown(window, { code: "KeyJ", ctrlKey: true });
    expect(document.activeElement).toBe(items()[2]);
  });

  it("goes to the first message unread at opening with Ctrl+J, or loads it when it is not on screen (T-426)", () => {
    const messages = [1, 2, 3].map((n) => ({ id: `m${n}`, author: "a", text: `Message ${n}`, files: [], own: false }));
    const props = { conversations: [{ id: "a", title: "Alpha" }], selectedId: "a", messages, onSend: vi.fn() };
    const { container, rerender } = render(<ChatWorkspace {...props} firstUnreadId="m2" />);
    const items = () => [...container.querySelectorAll<HTMLElement>(".bc-chat-thread-body .bc-chat-message")];
    fireEvent.keyDown(window, { code: "KeyJ", ctrlKey: true });
    expect(document.activeElement).toBe(items()[1]);
    // T-441: a line marks where they begin, just before that message.
    const line = container.querySelectorAll(".bc-chat-new-line");
    expect(line).toHaveLength(1);
    expect(line[0]!.nextElementSibling?.id).toBe("bc-msg-m2");
    rerender(<ChatWorkspace {...props} firstUnreadId="m1" />);
    expect(container.querySelector(".bc-chat-new-line")).toBeNull(); // not above the very first message
    const unreadJump = vi.fn();
    rerender(<ChatWorkspace {...props} firstUnreadId={null} unreadJump={unreadJump} />);
    fireEvent.keyDown(window, { code: "KeyJ", ctrlKey: true });
    expect(unreadJump).toHaveBeenCalledTimes(1);
    rerender(<ChatWorkspace {...props} />);
    fireEvent.keyDown(window, { code: "KeyJ", ctrlKey: true });
    expect(document.activeElement).toBe(items()[2]); // nothing unread: the newest
  });

  it("replies to the last message with Alt+Shift+R and reacts to it with Ctrl+Alt+R (T-403)", () => {
    const messages = [1, 2].map((n) => ({ id: `m${n}`, author: "a", text: `Message ${n}`, files: [], own: false }));
    const onReply = vi.fn();
    const onReact = vi.fn();
    const { container } = render(<ChatWorkspace conversations={[{ id: "a", title: "Alpha" }]} selectedId="a" messages={messages}
      onSend={vi.fn()} onReply={onReply} onReact={onReact} />);
    fireEvent.keyDown(window, { code: "KeyR", altKey: true, shiftKey: true });
    expect(onReply).toHaveBeenCalledWith("m2");
    fireEvent.keyDown(window, { code: "KeyR", altKey: true, ctrlKey: true });
    const picker = container.querySelector(".bc-chat-reaction-picker")!;
    expect(picker.closest(".bc-chat-message")!.textContent).toContain("Message 2");
    expect(document.activeElement).toBe(picker.querySelector("button"));
    fireEvent.click(document.activeElement!);
    expect(onReact).toHaveBeenCalledWith("m2", expect.any(String), true);
  });

  it("filters the chat list with Ctrl+Alt+U, C, B and clears it with Ctrl+Alt+Z (T-404)", () => {
    render(<ChatWorkspace conversations={[{ id: "a", title: "Alpha", unread: true }, { id: "b", title: "Beta" }]} selectedId={null} messages={[]} />);
    const pressed = () => screen.getAllByRole("button").filter((b) => b.classList.contains("bc-chat-filter") && b.getAttribute("aria-pressed") === "true").map((b) => b.textContent);
    expect(pressed()).toEqual(["chat.filter.all"]);
    fireEvent.keyDown(window, { code: "KeyU", ctrlKey: true, altKey: true });
    expect(pressed()).toEqual(["chat.filter.unread"]);
    expect(screen.queryByRole("button", { name: "Beta" })).toBeNull();
    fireEvent.keyDown(window, { code: "KeyC", ctrlKey: true, altKey: true });
    expect(pressed()).toEqual(["chat.filter.chats"]);
    fireEvent.keyDown(window, { code: "KeyB", ctrlKey: true, altKey: true });
    expect(pressed()).toEqual(["chat.filter.meetings"]);
    fireEvent.keyDown(window, { code: "KeyA", ctrlKey: true, altKey: true }); // no channels in this list
    expect(pressed()).toEqual(["chat.filter.meetings"]);
    fireEvent.keyDown(window, { code: "KeyZ", ctrlKey: true, altKey: true });
    expect(pressed()).toEqual(["chat.filter.all"]);
  });

  it("opens the chat's tabs with Alt+1 to Alt+9 (T-405)", () => {
    const onTabChange = vi.fn();
    const { container } = render(<ChatWorkspace conversations={[{ id: "a", title: "Alpha" }]} selectedId="a" messages={[]} onTabChange={onTabChange} />);
    const tabs = [...container.querySelectorAll<HTMLElement>(".bc-chat-tabs [role=tab]")];
    expect(tabs.length).toBeGreaterThan(1);
    fireEvent.keyDown(window, { code: "Digit2", altKey: true });
    expect(onTabChange).toHaveBeenLastCalledWith(tabs[1]!.id.replace("bc-tab-", ""));
    expect(document.activeElement).toBe(tabs[1]);
    onTabChange.mockClear();
    fireEvent.keyDown(window, { code: "Digit9", altKey: true }); // no ninth tab
    expect(onTabChange).not.toHaveBeenCalled();
  });

  it("starts a new chat with Ctrl+N, or Alt+N in a browser (T-406)", () => {
    const onNewChat = vi.fn();
    render(<ChatWorkspace conversations={[{ id: "a", title: "Alpha" }]} selectedId={null} messages={[]} onNewChat={onNewChat} />);
    fireEvent.keyDown(window, { code: "KeyN", ctrlKey: true });
    fireEvent.keyDown(window, { code: "KeyN", altKey: true });
    fireEvent.keyDown(window, { code: "KeyN", ctrlKey: true, altKey: true });
    expect(onNewChat).toHaveBeenCalledTimes(2);
  });

  it("opens the chat in a new window with Ctrl+O, only with a chat open (T-411)", () => {
    const onPopOut = vi.fn();
    const { rerender } = render(<ChatWorkspace conversations={[{ id: "a", title: "Alpha" }]} selectedId="a" messages={[]} onPopOut={onPopOut} />);
    expect(fireEvent.keyDown(window, { code: "KeyO", ctrlKey: true })).toBe(false);
    expect(onPopOut).toHaveBeenCalledTimes(1);
    rerender(<ChatWorkspace conversations={[{ id: "a", title: "Alpha" }]} selectedId={null} messages={[]} onPopOut={onPopOut} />);
    fireEvent.keyDown(window, { code: "KeyO", ctrlKey: true });
    expect(onPopOut).toHaveBeenCalledTimes(1);
  });

  it("moves a pinned chat up or down with Ctrl+Alt+Shift+arrows, not past either end (T-412)", () => {
    const onMovePinned = vi.fn();
    const { container } = render(<ChatWorkspace conversations={[{ id: "a", title: "Alpha", pinned: true }, { id: "b", title: "Beta", pinned: true }, { id: "c", title: "Gamma" }]}
      selectedId={null} messages={[]} onMovePinned={onMovePinned} />);
    const row = (id: string) => container.querySelector<HTMLElement>(`[data-conversation="${id}"]`)!;
    fireEvent.keyDown(row("b"), { key: "ArrowUp", ctrlKey: true, altKey: true, shiftKey: true });
    expect(onMovePinned).toHaveBeenLastCalledWith("b", -1);
    fireEvent.keyDown(row("a"), { key: "ArrowDown", ctrlKey: true, altKey: true, shiftKey: true });
    expect(onMovePinned).toHaveBeenLastCalledWith("a", 1);
    fireEvent.keyDown(row("a"), { key: "ArrowUp", ctrlKey: true, altKey: true, shiftKey: true }); // already first
    fireEvent.keyDown(row("c"), { key: "ArrowUp", ctrlKey: true, altKey: true, shiftKey: true }); // not pinned
    expect(onMovePinned).toHaveBeenCalledTimes(2);
  });

  it("goes to the list's filter box with Ctrl+Shift+F and shows a group's people with Alt+P (T-414)", () => {
    const onShowMembers = vi.fn();
    const { rerender } = render(<ChatWorkspace conversations={[{ id: "g", title: "Team", group: true }, { id: "p", title: "Pat" }]} selectedId="g" messages={[]} onShowMembers={onShowMembers} />);
    fireEvent.keyDown(window, { code: "KeyF", ctrlKey: true, shiftKey: true });
    expect(document.activeElement).toBe(screen.getByPlaceholderText("chat.search"));
    fireEvent.keyDown(window, { code: "KeyP", altKey: true });
    expect(onShowMembers).toHaveBeenCalledTimes(1);
    rerender(<ChatWorkspace conversations={[{ id: "g", title: "Team", group: true }, { id: "p", title: "Pat" }]} selectedId="p" messages={[]} onShowMembers={onShowMembers} />);
    fireEvent.keyDown(window, { code: "KeyP", altKey: true }); // not a group
    expect(onShowMembers).toHaveBeenCalledTimes(1);
  });

  it("sizes the chat list from its divider and the keyboard, and gives back the default with Ctrl+Shift+Enter (T-417)", () => {
    localStorage.removeItem("bc.chat.listWidth");
    const { container, unmount } = render(<ChatWorkspace conversations={[{ id: "a", title: "Alpha" }]} selectedId={null} messages={[]} />);
    const chat = container.querySelector<HTMLElement>(".bc-chat")!;
    const divider = screen.getByRole("separator", { name: "chat.listWidth" });
    expect(divider.getAttribute("aria-valuenow")).toBe("20");
    fireEvent.keyDown(window, { key: "Enter", code: "Enter", ctrlKey: true, altKey: true });
    expect(document.activeElement).toBe(divider);
    fireEvent.keyDown(divider, { key: "ArrowRight" });
    fireEvent.keyDown(divider, { key: "ArrowRight" });
    expect(chat.style.getPropertyValue("--bc-chat-list-width")).toBe("22rem");
    fireEvent.keyDown(divider, { key: "Home" });
    expect(divider.getAttribute("aria-valuenow")).toBe("14");
    expect(localStorage.getItem("bc.chat.listWidth")).toBe("14");
    unmount();
    // Kept on this device.
    const again = render(<ChatWorkspace conversations={[{ id: "a", title: "Alpha" }]} selectedId={null} messages={[]} />);
    expect(again.container.querySelector<HTMLElement>(".bc-chat")!.style.getPropertyValue("--bc-chat-list-width")).toBe("14rem");
    fireEvent.keyDown(window, { key: "Enter", code: "Enter", ctrlKey: true, shiftKey: true });
    expect(again.container.querySelector<HTMLElement>(".bc-chat")!.style.getPropertyValue("--bc-chat-list-width")).toBe("");
    expect(localStorage.getItem("bc.chat.listWidth")).toBeNull();
  });

  it("folds a section from its heading or every section with Alt+Q, and keeps it so (T-418)", () => {
    localStorage.removeItem("bc.chat.foldedSections");
    const props = { conversations: [{ id: "a", title: "Alpha" }, { id: "b", title: "Beta" }], selectedId: null, messages: [],
      sections: [{ id: "s1", name: "Today", conversationIds: ["a"] }, { id: "s2", name: "Later", conversationIds: ["b"] }] };
    const { container, unmount } = render(<ChatWorkspace {...props} />);
    const folds = () => [...container.querySelectorAll<HTMLButtonElement>(".bc-chat-fold")];
    const shown = () => [...container.querySelectorAll(".bc-chat-custom-section .bc-chat-conversation strong")].map((e) => e.textContent);
    expect(shown()).toEqual(["Alpha", "Beta"]);
    fireEvent.click(folds()[0]!);
    expect(folds()[0]!.getAttribute("aria-expanded")).toBe("false");
    expect(shown()).toEqual(["Beta"]);
    fireEvent.keyDown(window, { code: "KeyQ", altKey: true });
    expect(shown()).toEqual([]);
    unmount();
    const again = render(<ChatWorkspace {...props} />);
    expect([...again.container.querySelectorAll(".bc-chat-custom-section .bc-chat-conversation")]).toHaveLength(0); // kept
    fireEvent.keyDown(window, { code: "KeyQ", altKey: true }); // all folded: open them all
    expect([...again.container.querySelectorAll(".bc-chat-custom-section .bc-chat-conversation")]).toHaveLength(2);
    localStorage.removeItem("bc.chat.foldedSections");
  });

  it("filters the list and reports the chosen conversation", () => {
    const onSelect = vi.fn();
    render(<ChatWorkspace conversations={[{ id: "a", title: "Alpha" }, { id: "b", title: "Beta" }]} selectedId={null} messages={[]} onSelect={onSelect} />);
    fireEvent.change(screen.getByRole("textbox", { name: "chat.search" }), { target: { value: "bet" } });
    expect(screen.queryByRole("button", { name: "Alpha" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Beta" }));
    expect(onSelect).toHaveBeenCalledWith("b");
    fireEvent.change(screen.getByRole("textbox", { name: "chat.search" }), { target: { value: "missing" } });
    expect(screen.getByText("chat.noResults")).toBeTruthy();
  });

  it("puts pinned chats in their own section, filters by state and sends list actions", () => {
    const onListAction = vi.fn();
    render(<ChatWorkspace selectedId={null} messages={[]} onListAction={onListAction} conversations={[
      { id: "p", title: "Pinned one", pinned: true },
      { id: "u", title: "Unread one", unread: true },
      { id: "m", title: "Muted one", muted: true },
      { id: "x", title: "Meeting one", meeting: true },
    ]} />);
    expect(screen.getByText("chat.pinned")).toBeTruthy();
    // T-011: muted chats sit in their own section under the others.
    const mutedSection = screen.getByRole("group", { name: "chat.mutedSection" });
    expect(within(mutedSection).getByRole("button", { name: /Muted one/ })).toBeTruthy();
    expect(within(mutedSection).queryByRole("button", { name: /^Unread one ?chat.filter.unread$/ })).toBeNull();
    // T-823: the Meeting chats section is off until turned on in Settings; then it holds the meeting chats, in the chosen order.
    expect(screen.queryByRole("group", { name: "chat.meetingSection" })).toBeNull();
    act(() => useSession.setState((state) => ({ settings: { ...state.settings, meetingChatsSection: true, systemSectionOrder: ["muted", "meetings"] } })));
    const meetingSection = screen.getByRole("group", { name: "chat.meetingSection" });
    expect(within(meetingSection).getByRole("button", { name: /Meeting one/ })).toBeTruthy();
    expect(within(meetingSection).queryByRole("button", { name: /Unread one/ })).toBeNull();
    expect(screen.getAllByRole("group").filter((g) => g.getAttribute("aria-label")?.endsWith("Section")).map((g) => g.getAttribute("aria-label")))
      .toEqual(["chat.mutedSection", "chat.meetingSection"]);
    // Muted chats section turned off: muted chats stay among the others.
    act(() => useSession.setState((state) => ({ settings: { ...state.settings, mutedChatsSection: false } })));
    expect(screen.queryByRole("group", { name: "chat.mutedSection" })).toBeNull();
    expect(screen.getByRole("button", { name: /Muted one/ })).toBeTruthy();
    act(() => useSession.setState((state) => ({ settings: { ...state.settings, mutedChatsSection: undefined, meetingChatsSection: undefined, systemSectionOrder: undefined } })));

    fireEvent.click(screen.getByRole("button", { name: "chat.filter.unread" }));
    expect(screen.queryByRole("button", { name: "Pinned one" })).toBeNull();
    expect(screen.getByRole("button", { name: /^Unread one ?chat.filter.unread$/ })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "chat.filter.meetings" }));
    expect(screen.getByRole("button", { name: "Meeting one" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: /^Unread one ?chat.filter.unread$/ })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "chat.filter.muted" }));
    expect(screen.getByRole("button", { name: /Muted one/ })).toBeTruthy();

    // A menu opened near the end of the list is scrolled to, not left below the edge (BUG-267).
    const scrolled = vi.fn();
    const before = Element.prototype.scrollIntoView;
    Element.prototype.scrollIntoView = scrolled;
    fireEvent.click(screen.getByRole("button", { name: "chat.moreOptions" }));
    expect(scrolled.mock.contexts).toContain(screen.getByRole("menu"));
    Element.prototype.scrollIntoView = before;
    fireEvent.click(screen.getByRole("menuitem", { name: "chat.unmute" }));
    expect(onListAction).toHaveBeenCalledWith("m", "unmute");
    expect(screen.queryByRole("menu")).toBeNull();
    // T-589: a meeting chat can be left from its menu; other chats have no such item.
    fireEvent.click(screen.getByRole("button", { name: "chat.filter.meetings" }));
    fireEvent.click(screen.getByRole("button", { name: "chat.moreOptions" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "chat.leaveMeetingChat" }));
    // T-745: the Leave dialog, optionally removing the chat history.
    fireEvent.click(screen.getByRole("checkbox", { name: "chat.leaveRemoveHistory" }));
    fireEvent.click(screen.getByRole("button", { name: "chat.leaveConfirmButton" }));
    expect(onListAction).toHaveBeenCalledWith("x", "leaveRemoveHistory");
  });

  it("shows a channel filed in a section among its chats, in the section's order (T-014)", () => {
    render(<ChatWorkspace selectedId={null} messages={[]} conversations={[{ id: "a", title: "Alpha" }]}
      sections={[{ id: "s1", name: "Today", conversationIds: ["ch1", "a"] }]}
      sectionChannel={(id) => id === "ch1" ? <p>channel one</p> : null} />);
    const section = screen.getByRole("group", { name: "Today" });
    expect(Array.from(section.querySelectorAll("p, strong")).map((node) => node.textContent)).toEqual(["channel one", "Alpha"]);
  });

  it("files a channel dropped on a section (T-014)", () => {
    const onDropChannel = vi.fn();
    render(<ChatWorkspace selectedId={null} messages={[]} conversations={[{ id: "a", title: "Alpha" }]}
      sections={[{ id: "s1", name: "Today", conversationIds: ["a"] }]} onDropChannel={onDropChannel} />);
    const data = new Map([["application/x-bluechat-channel", "t1:c9"]]);
    const dataTransfer = { getData: (type: string) => data.get(type) ?? "", types: [...data.keys()] };
    const section = screen.getByRole("group", { name: "Today" });
    fireEvent.dragOver(section, { dataTransfer });
    fireEvent.drop(section, { dataTransfer });
    expect(onDropChannel).toHaveBeenCalledWith("t1", "c9", "s1");
  });

  it("searches with Ctrl+F, jumps to a result and pages the thread", () => {
    const onSearchChange = vi.fn(); const onJumpTo = vi.fn(); const onLoadOlder = vi.fn(); const onJumpLatest = vi.fn(); const unreadJump = vi.fn();
    const { rerender } = render(<ChatWorkspace conversations={[{ id: "c", title: "Chat" }]} selectedId="c" messages={[{ id: "m", author: "a", text: "x", files: [], own: false }]}
      onSearchChange={onSearchChange} search={null} hasOlder onLoadOlder={onLoadOlder} onJumpLatest={onJumpLatest} unreadJump={unreadJump} />);
    fireEvent.keyDown(window, { key: "f", ctrlKey: true });
    expect(onSearchChange).toHaveBeenCalledWith("");
    fireEvent.click(screen.getByRole("button", { name: "chat.loadOlder" }));
    expect(onLoadOlder).toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "chat.jumpLatest" }));
    expect(onJumpLatest).toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "chat.jumpUnread" }));
    expect(unreadJump).toHaveBeenCalled();

    rerender(<ChatWorkspace conversations={[{ id: "c", title: "Chat" }]} selectedId="c" messages={[]} onSearchChange={onSearchChange} onJumpTo={onJumpTo}
      search={{ query: "dang", loading: false, results: [{ id: "r", sequence: 7, author: "Ann", text: "Đặng", when: "" }] }} />);
    fireEvent.click(screen.getByRole("button", { name: /Ann/ }));
    expect(onJumpTo).toHaveBeenCalledWith(7, "r");
    fireEvent.keyDown(screen.getByRole("textbox", { name: "chat.searchInChat" }), { key: "Escape" });
    expect(onSearchChange).toHaveBeenLastCalledWith(null);
  });

  it("marks a chat whose unread messages name me (T-322)", () => {
    render(<ChatWorkspace conversations={[{ id: "a", title: "Ann", unread: true, mentioned: true }, { id: "b", title: "Ben", unread: true }]} selectedId={null} messages={[]} />);
    expect(screen.getAllByRole("img", { name: "chat.mentionedMark" })).toHaveLength(1);
    expect(screen.getByRole("button", { name: /Ann/ }).textContent).toContain("@");
  });

  it("marks every chat read from the button or Shift+Enter in the list, but not while typing (T-319)", () => {
    const onMarkAllRead = vi.fn();
    render(<ChatWorkspace conversations={[{ id: "c", title: "Chat", unread: true }]} selectedId={null} messages={[]} onMarkAllRead={onMarkAllRead} />);
    fireEvent.click(screen.getByRole("button", { name: "chat.markAllRead" }));
    expect(onMarkAllRead).toHaveBeenCalledTimes(1);
    fireEvent.keyDown(screen.getAllByRole("button", { name: /Chat/ })[0]!, { key: "Enter", shiftKey: true });
    expect(onMarkAllRead).toHaveBeenCalledTimes(2);
    fireEvent.keyDown(screen.getByPlaceholderText("chat.search"), { key: "Enter", shiftKey: true });
    expect(onMarkAllRead).toHaveBeenCalledTimes(2);
    // Shift+Escape too (T-408).
    fireEvent.keyDown(screen.getAllByRole("button", { name: /Chat/ })[0]!, { key: "Escape", shiftKey: true });
    expect(onMarkAllRead).toHaveBeenCalledTimes(3);
    fireEvent.keyDown(screen.getByPlaceholderText("chat.search"), { key: "Escape", shiftKey: true });
    expect(onMarkAllRead).toHaveBeenCalledTimes(3);
  });

  it("filters a search by sender, kind of file and dates; any filter searches without words (T-312)", () => {
    const onSearchFiltersChange = vi.fn();
    const props = { conversations: [{ id: "c", title: "Chat" }], selectedId: "c", messages: [], onSearchChange: vi.fn(), onSearchFiltersChange,
      searchPeople: [{ id: "u1", name: "Ann" }, { id: "u2", name: "Bob" }] };
    const { rerender } = render(<ChatWorkspace {...props} search={{ query: "", loading: false, results: [] }} />);
    const filters = screen.getByRole("group", { name: "chat.searchFilters" });
    fireEvent.change(within(filters).getByRole("combobox", { name: "chat.searchSender" }), { target: { value: "u2" } });
    expect(onSearchFiltersChange).toHaveBeenLastCalledWith({ senderId: "u2" });
    fireEvent.change(within(filters).getByRole("combobox", { name: "chat.searchFileType" }), { target: { value: "pdf" } });
    expect(onSearchFiltersChange).toHaveBeenLastCalledWith({ fileType: "pdf" });
    fireEvent.change(within(filters).getByLabelText("chat.searchFrom"), { target: { value: "2026-12-01" } });
    expect(onSearchFiltersChange).toHaveBeenLastCalledWith({ from: "2026-12-01" });

    rerender(<ChatWorkspace {...props} searchFilters={{ senderId: "u2" }} search={{ query: "", loading: false, results: [] }} />);
    expect(screen.queryByText("chat.searchHint")).toBeNull();
    expect(screen.getByText("chat.searchNone")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "chat.searchClearFilters" }));
    expect(onSearchFiltersChange).toHaveBeenLastCalledWith({});
  });

  it("shows when each result was sent, marks the match and filters to messages with files", () => {
    const onSearchFilesChange = vi.fn();
    const props = { conversations: [{ id: "c", title: "Chat" }], selectedId: "c", messages: [], onSearchChange: vi.fn(), onSearchFilesChange };
    const { rerender } = render(<ChatWorkspace {...props} search={{ query: "", loading: false, results: [] }} />);
    expect(screen.getByText("chat.searchHint")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "chat.searchWithFiles" }));
    expect(onSearchFilesChange).toHaveBeenCalledWith(true);

    rerender(<ChatWorkspace {...props} search={{ query: "bao cao", loading: false, hasAttachment: true, results: [
      { id: "a", sequence: 3, author: "Ann", text: "Gửi Báo cáo quý", when: "Nov 29, 2026, 9:00 AM", files: ["notes.txt"] },
      { id: "b", sequence: 2, author: "Bob", text: "", when: "Nov 28, 2026, 8:00 AM", files: ["Bao cao.pdf"] },
    ] }} />);
    expect(screen.getByRole("button", { name: "chat.searchWithFiles" }).getAttribute("aria-pressed")).toBe("true");
    expect(screen.getByText("Nov 29, 2026, 9:00 AM").tagName).toBe("TIME");
    expect([...document.querySelectorAll(".bc-chat-search-results mark")].map((mark) => mark.textContent)).toEqual(["Báo cáo", "Bao cao"]);
    expect(screen.getByText("notes.txt")).toBeTruthy();

    rerender(<ChatWorkspace {...props} search={{ query: "", loading: false, hasAttachment: true, results: [] }} />);
    expect(screen.getByText("chat.searchNone")).toBeTruthy();
    rerender(<ChatWorkspace {...props} search={{ query: "x", loading: false, hasAttachment: true, results: [] }} />);
    expect(screen.getByText("chat.searchHintFiles")).toBeTruthy();
  });

  it("shows a section's unread chats only, with its read ones behind the eye (T-832)", () => {
    localStorage.removeItem("bc.chat.unreadOnlySections");
    const onSelect = vi.fn();
    render(<ChatWorkspace selectedId={null} messages={[]} onSelect={onSelect} onSectionAction={vi.fn()} onListAction={vi.fn()}
      sections={[{ id: "s1", name: "Work", conversationIds: ["a", "b"] }]}
      conversations={[{ id: "a", title: "Alpha", unread: true }, { id: "b", title: "Beta" }]} />);
    const work = () => screen.getByRole("group", { name: "Work" });
    expect(screen.queryByRole("button", { name: "chat.sections.seeRead" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "chat.sections.options" }));
    fireEvent.click(screen.getByRole("menuitemcheckbox", { name: "chat.sections.unreadOnly" }));
    expect(work().textContent).toContain("Alpha");
    expect(work().textContent).not.toContain("Beta");
    expect(localStorage.getItem("bc.chat.unreadOnlySections")).toBe(JSON.stringify(["s1"]));
    fireEvent.click(screen.getByRole("button", { name: "chat.sections.seeRead" }));
    const read = screen.getByRole("group", { name: "chat.sections.readList" });
    fireEvent.click(within(read).getByRole("button", { name: /Beta/ }));
    expect(onSelect).toHaveBeenCalledWith("b");
    // Back to every chat.
    fireEvent.click(screen.getByRole("button", { name: "chat.sections.options" }));
    fireEvent.click(screen.getByRole("menuitemcheckbox", { name: "chat.sections.unreadOnly" }));
    expect(work().textContent).toContain("Beta");
    localStorage.removeItem("bc.chat.unreadOnlySections");
  });

  it("lists chats under their sections and offers section actions", () => {
    const onSectionAction = vi.fn();
    render(<ChatWorkspace selectedId={null} messages={[]} onSectionAction={onSectionAction} onListAction={vi.fn()}
      sections={[{ id: "s1", name: "Work", conversationIds: ["b"] }, { id: "s2", name: "Family", conversationIds: [] }]}
      conversations={[{ id: "a", title: "Alpha" }, { id: "b", title: "Beta" }]} />);
    const work = screen.getByRole("group", { name: "Work" });
    expect(work.textContent).toContain("Beta");
    expect(work.textContent).not.toContain("Alpha");
    expect(screen.getByRole("group", { name: "Family" }).textContent).toContain("chat.sections.empty");

    // Alpha is in no section: it can move to either section or a new one.
    fireEvent.click(screen.getAllByRole("button", { name: "chat.moreOptions" }).at(-1)!);
    expect(screen.getAllByRole("menuitem", { name: "chat.sections.moveTo" })).toHaveLength(2);
    expect(screen.queryByRole("menuitem", { name: "chat.sections.removeFrom" })).toBeNull();
    fireEvent.click(screen.getAllByRole("menuitem", { name: "chat.sections.moveTo" })[0]!);
    expect(onSectionAction).toHaveBeenCalledWith({ type: "assign", conversationId: "a", sectionId: "s1" });

    fireEvent.click(screen.getAllByRole("button", { name: "chat.sections.options" })[0]!);
    expect(screen.queryByRole("menuitem", { name: "chat.sections.up" })).toBeNull();
    fireEvent.click(screen.getByRole("menuitem", { name: "chat.sections.down" }));
    expect(onSectionAction).toHaveBeenLastCalledWith({ type: "move", id: "s1", direction: 1 });
    fireEvent.click(screen.getByRole("button", { name: "chat.sections.new" }));
    expect(onSectionAction).toHaveBeenLastCalledWith({ type: "create" });
  });

  it("shows upload progress while files are sent", () => {
    render(<ChatWorkspace conversations={[{ id: "c", title: "Chat" }]} selectedId="c" messages={[]} uploadProgress={{ sent: 25, total: 100 }} />);
    expect((screen.getByRole("progressbar") as HTMLProgressElement).value).toBe(25);
  });
});
