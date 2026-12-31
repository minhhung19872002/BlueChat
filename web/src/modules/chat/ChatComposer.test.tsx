import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ChatComposer } from "./ChatComposer";
import { useSession } from "../../store/session";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
vi.mock("./RichEditor", () => import("./richEditorStub"));
vi.mock("./ClipRecorder", () => ({
  ClipRecorder: ({ onDone, onClose }: { onDone: (file: File) => void; onClose: () => void }) => (
    <div role="dialog" aria-label="clip.title"><button type="button" onClick={() => { onDone(new File(["x"], "video-clip.webm", { type: "video/webm" })); onClose(); }}>done</button></div>),
}));
const { chooseStatus } = vi.hoisted(() => ({ chooseStatus: vi.fn().mockResolvedValue(undefined) }));
vi.mock("../../presence/StatusMenu", () => ({ chooseStatus }));
const { peer } = vi.hoisted(() => ({ peer: { current: null as unknown } }));
vi.mock("../../presence/presenceStore", () => ({ usePresence: (id?: string) => id ? peer.current : null }));
vi.mock("../../api/stickers", async (original) => ({
  ...(await original<typeof import("../../api/stickers")>()),
  stickerImage: () => Promise.resolve("blob:sticker"),
  useStickers: () => ({ enabled: true, canUpload: false, stickers: [{ id: "s1", name: "Wave", key: "sticker:s1", createdBy: null, canDelete: false }] }),
}));
afterEach(cleanup);

describe("chat composer", () => {
  it("opens the clip recorder with Alt+Shift+E or its button, and attaches the clip (T-462)", () => {
    render(<ChatComposer onSend={vi.fn()} />);
    fireEvent.keyDown(screen.getByRole("textbox"), { code: "KeyE", key: "E", altKey: true, shiftKey: true });
    fireEvent.click(screen.getByRole("button", { name: "done" }));
    expect(screen.queryByRole("dialog", { name: "clip.title" })).toBeNull();
    expect(screen.getByText("video-clip.webm")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "clip.title" }));
    expect(screen.getByRole("dialog", { name: "clip.title" })).toBeTruthy();
  });

  it("opens the clip recorder with /record (T-466)", () => {
    const send = vi.fn();
    render(<ChatComposer onSend={send} />);
    fireEvent.change(screen.getByRole("textbox"), { target: { value: "/rec" } });
    fireEvent.click(screen.getByRole("button", { name: /\/record/ }));
    expect(screen.getByRole("dialog", { name: "clip.title" })).toBeTruthy();
    expect(send).not.toHaveBeenCalled();
  });

  it("expands with Ctrl+Shift+X, attaches with Alt+Shift+O and marks important with Ctrl+Shift+I (T-420)", () => {
    render(<ChatComposer onSend={vi.fn()} importanceEnabled />);
    const input = screen.getByRole("textbox");
    const toggle = screen.getByRole("button", { name: "composer.format.toggle" });
    expect(toggle.getAttribute("aria-pressed")).toBe("false");
    fireEvent.keyDown(input, { code: "F10", key: "F10", altKey: true }); // T-435: the toolbar, opened first
    expect(toggle.getAttribute("aria-pressed")).toBe("true");
    fireEvent.keyDown(input, { code: "KeyX", key: "X", ctrlKey: true, shiftKey: true });
    expect(toggle.getAttribute("aria-pressed")).toBe("false");
    fireEvent.keyDown(input, { code: "KeyX", key: "X", ctrlKey: true, shiftKey: true });
    expect(toggle.getAttribute("aria-pressed")).toBe("true");
    const picker = document.querySelector<HTMLInputElement>("input[type=file]")!;
    const click = vi.spyOn(picker, "click").mockImplementation(() => undefined);
    fireEvent.keyDown(input, { code: "KeyO", key: "O", altKey: true, shiftKey: true });
    expect(click).toHaveBeenCalledTimes(1);
    const importance = screen.getByRole("combobox", { name: "composer.importance" }) as HTMLSelectElement;
    fireEvent.keyDown(input, { code: "KeyI", key: "I", ctrlKey: true, shiftKey: true });
    expect(importance.value).toBe("1");
    fireEvent.keyDown(input, { code: "KeyI", key: "I", ctrlKey: true, shiftKey: true });
    expect(importance.value).toBe("0");
  });

  it("sends a picked sticker at once as its own message and keeps what is being typed (docs/00 D82)", async () => {
    const send = vi.fn().mockResolvedValue(undefined);
    render(<ChatComposer onSend={send} />);
    const input = screen.getByRole("textbox") as HTMLTextAreaElement;
    fireEvent.change(input, { target: { value: "half a sentence" } });
    fireEvent.click(screen.getByRole("button", { name: "sticker.title" }));
    fireEvent.click(await screen.findByRole("button", { name: "sticker.send" }));
    await waitFor(() => expect(send).toHaveBeenCalledWith({
      text: "Wave", html: '<p><span data-type="sticker" data-id="sticker:s1">Wave</span></p>', files: [], importance: 0, draftRevision: 0,
    }));
    expect(input.value).toBe("half a sentence");
    await waitFor(() => expect(screen.queryByRole("dialog", { name: "sticker.title" })).toBeNull());
  });

  it("attaches files already in BlueChat from the cloud picker and sends them with the message (T-335)", async () => {
    const send = vi.fn().mockResolvedValue(undefined);
    const load = () => Promise.resolve([
      { fileId: "f1", name: "plan.pdf", size: 10, messageId: "m1", conversationId: "c1", sequence: 1, teamId: null, channelId: null, sentAt: "", place: "Lan" },
      { fileId: "f1", name: "plan.pdf", size: 10, messageId: "m2", conversationId: "c2", sequence: 4, teamId: null, channelId: null, sentAt: "", place: "Minh" },
      { fileId: "f2", name: "budget.xlsx", size: 20, messageId: "m3", conversationId: "c1", sequence: 2, teamId: null, channelId: null, sentAt: "", place: null }]);
    render(<ChatComposer onSend={send} loadCloudFiles={load} />);
    fireEvent.click(screen.getByRole("button", { name: "composer.cloudFiles" }));
    const picker = await screen.findByRole("dialog", { name: "composer.cloudFiles" });
    await waitFor(() => expect(picker.querySelectorAll("li")).toHaveLength(2)); // one line per file
    fireEvent.change(screen.getByRole("searchbox", { name: "composer.cloudFilter" }), { target: { value: "bud" } });
    expect(picker.querySelectorAll("li")).toHaveLength(1);
    fireEvent.click(screen.getByRole("checkbox"));
    fireEvent.click(screen.getByRole("button", { name: "composer.cloudAttach" }));
    expect(screen.queryByRole("dialog", { name: "composer.cloudFiles" })).toBeNull();
    expect(screen.getByText("budget.xlsx")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: /composer.send/ }));
    await waitFor(() => expect(send).toHaveBeenCalledWith(expect.objectContaining({ files: [], cloudFiles: [{ fileId: "f2", name: "budget.xlsx", size: 20 }] })));
    await waitFor(() => expect(screen.queryByText("budget.xlsx")).toBeNull());
  });

  it("lists the / commands, runs one on a click or on send, and sends nothing (T-114)", async () => {
    const send = vi.fn().mockResolvedValue(undefined);
    const mute = vi.fn();
    render(<ChatComposer onSend={send} commands={[{ name: "mute", label: "composer.command.mute", run: mute }]} />);
    const input = screen.getByRole("textbox") as HTMLTextAreaElement;
    fireEvent.change(input, { target: { value: "/" } });
    expect(screen.getByRole("listbox", { name: "composer.commands" })).toBeTruthy();
    fireEvent.change(input, { target: { value: "/b" } });
    expect(screen.getAllByRole("option").map((option) => option.textContent)).toEqual(["/brbsearch.command.brb", "/busysearch.command.busy"]);
    fireEvent.click(screen.getByRole("button", { name: /\/busy/ }));
    expect(chooseStatus).toHaveBeenCalledWith(1);
    expect(input.value).toBe("");
    fireEvent.change(input, { target: { value: "/mute" } });
    fireEvent.click(screen.getByRole("button", { name: "composer.send" }));
    expect(mute).toHaveBeenCalledTimes(1);
    expect(send).not.toHaveBeenCalled();
    fireEvent.change(input, { target: { value: "/nothing here" } });
    expect(screen.queryByRole("listbox")).toBeNull();
    fireEvent.change(input, { target: { value: "/code" } });
    fireEvent.click(screen.getByRole("button", { name: /\/code/ }));
    expect(input.value).toBe("<pre><code></code></pre>");
  });

  it("says why the server refused a message, such as a data loss prevention policy, and keeps the draft (BUG-136)", async () => {
    const { ApiError } = await import("../../api/errors");
    const send = vi.fn().mockRejectedValue(new ApiError(422, "dlp_blocked", "The message has protected information, so it was not sent."));
    render(<ChatComposer onSend={send} />);
    const input = screen.getByRole("textbox") as HTMLTextAreaElement;
    fireEvent.change(input, { target: { value: "card 4111 1111 1111 1111" } });
    fireEvent.click(screen.getByRole("button", { name: "composer.send" }));
    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain("The message has protected information, so it was not sent.");
    expect(alert.textContent).toContain("composer.draftKept");
    expect(input.value).toBe("card 4111 1111 1111 1111");
  });

  it("preserves the draft when sending fails and clears it after a retry succeeds", async () => {
    const send = vi.fn().mockRejectedValueOnce(new Error("offline")).mockResolvedValueOnce(undefined);
    render(<ChatComposer onSend={send} />);
    const input = screen.getByRole("textbox") as HTMLTextAreaElement;
    fireEvent.change(input, { target: { value: "hello" } });
    fireEvent.click(screen.getByRole("button", { name: "composer.send" }));
    await screen.findByRole("alert");
    expect(input.value).toBe("hello");
    fireEvent.click(screen.getByRole("button", { name: "composer.send" }));
    await waitFor(() => expect(input.value).toBe(""));
    expect(send).toHaveBeenCalledTimes(2);
    expect(send).toHaveBeenLastCalledWith({ text: "hello", html: "hello", files: [], importance: 0, draftRevision: expect.any(Number) });
  });

  it("frees the box at once: what is typed meanwhile is the next message, sent after the first; a refused one comes back (BUG-170)", async () => {
    const answers: { ok: () => void; no: () => void }[] = [];
    const send = vi.fn(() => new Promise<void>((resolve, reject) => { answers.push({ ok: resolve, no: () => reject(new Error("offline")) }); }));
    render(<ChatComposer onSend={send} />);
    const input = screen.getByRole("textbox") as HTMLTextAreaElement;
    const write = (value: string) => { fireEvent.change(input, { target: { value } }); };
    write("one");
    fireEvent.click(screen.getByRole("button", { name: "composer.send" }));
    expect(input.value).toBe("");
    expect(screen.getByRole("status").textContent).toBe("composer.sending");
    const leave = () => { const event = new Event("beforeunload", { cancelable: true }); window.dispatchEvent(event); return event.defaultPrevented; };
    expect(leave()).toBe(true); // it would be lost
    write("two");
    fireEvent.click(screen.getByRole("button", { name: "composer.send" }));
    write("thr");
    await waitFor(() => expect(send).toHaveBeenCalledTimes(1)); // the second waits for the first
    answers[0]!.ok();
    await waitFor(() => expect(send).toHaveBeenCalledTimes(2));
    expect(send).toHaveBeenLastCalledWith(expect.objectContaining({ text: "two" }));
    answers[1]!.no();
    await screen.findByRole("alert");
    expect(input.value).toBe("two\nthr");
    expect(screen.queryByText("composer.sending")).toBeNull();
    expect(leave()).toBe(false);
  });

  it("keeps a message that could not be sent as the chat's draft when the chat was left meanwhile (BUG-170)", async () => {
    let refuse!: () => void;
    const onDraftChange = vi.fn();
    const view = render(<ChatComposer onSend={() => new Promise<void>((_, reject) => { refuse = () => reject(new Error("offline")); })} onDraftChange={onDraftChange} />);
    fireEvent.change(screen.getByRole("textbox"), { target: { value: "hello" } });
    fireEvent.click(screen.getByRole("button", { name: "composer.send" }));
    await waitFor(() => expect(refuse).toBeTruthy());
    view.unmount();
    expect(onDraftChange).not.toHaveBeenCalled();
    refuse();
    await waitFor(() => expect(onDraftChange).toHaveBeenCalledWith("hello", 0, "hello", expect.any(Number)));
  });

  it("finds the attached files again when the chat is opened again, and asks before the page closes with some left (T-967)", async () => {
    const leave = () => { const event = new Event("beforeunload", { cancelable: true }); window.dispatchEvent(event); return event.defaultPrevented; };
    const file = new File(["content"], "notes.txt", { type: "text/plain" });
    const names = () => screen.queryAllByRole("button", { name: "composer.removeFile" }).length;
    const first = render(<ChatComposer chatId="c1" onSend={vi.fn()} />);
    fireEvent.change(screen.getByLabelText("composer.files"), { target: { files: [file] } });
    first.unmount();
    const other = render(<ChatComposer chatId="c2" onSend={vi.fn()} />);
    expect(names()).toBe(0);
    expect(leave()).toBe(true);
    other.unmount();
    let refuse!: () => void;
    const send = vi.fn(() => new Promise<void>((_, reject) => { refuse = () => reject(new Error("offline")); }));
    const again = render(<ChatComposer chatId="c1" onSend={send} />);
    expect(names()).toBe(1);
    // Sent, the chat left, and it could not go: the file is there again.
    fireEvent.click(screen.getByRole("button", { name: "composer.send" }));
    await waitFor(() => expect(send).toHaveBeenCalledWith(expect.objectContaining({ files: [file] })));
    again.unmount();
    expect(leave()).toBe(false);
    refuse();
    await waitFor(() => expect(leave()).toBe(true));
    render(<ChatComposer chatId="c1" onSend={vi.fn()} />);
    fireEvent.click(screen.getByRole("button", { name: "composer.removeFile" }));
    expect(leave()).toBe(false);
  });

  it("passes attached files to the caller and avoids duplicate sends while pending", async () => {
    let finish!: () => void;
    const send = vi.fn(() => new Promise<void>((resolve) => { finish = resolve; }));
    render(<ChatComposer onSend={send} />);
    const file = new File(["content"], "notes.txt", { type: "text/plain" });
    fireEvent.change(screen.getByLabelText("composer.files"), { target: { files: [file] } });
    const button = screen.getByRole("button", { name: "composer.send" }) as HTMLButtonElement;
    fireEvent.click(button);
    fireEvent.submit(screen.getByRole("form"));
    await waitFor(() => expect(send).toHaveBeenCalled());
    expect(send).toHaveBeenCalledTimes(1);
    expect(send).toHaveBeenCalledWith({ text: "", html: "", files: [file], importance: 0, draftRevision: expect.any(Number) });
    expect(button.disabled).toBe(true);
    finish();
    await waitFor(() => expect(screen.queryByText("notes.txt")).toBeNull());
  });

  it("does not expose file controls when the delivery path does not support attachments", () => {
    render(<ChatComposer attachmentsEnabled={false} onSend={vi.fn()} />);
    expect(screen.queryByLabelText("composer.files")).toBeNull();
    expect(screen.queryByRole("button", { name: "composer.chooseFile" })).toBeNull();
    expect((screen.getByRole("button", { name: "composer.send" }) as HTMLButtonElement).disabled).toBe(true);
  });

  it("opens with the saved draft, saves typing after a pause and sends the chosen importance", async () => {
    vi.useFakeTimers();
    try {
      const send = vi.fn().mockResolvedValue(undefined);
      const onDraftChange = vi.fn();
      render(<ChatComposer onSend={send} initialHtml="draft text" initialImportance={1} onDraftChange={onDraftChange} importanceEnabled />);
      const input = screen.getByRole("textbox") as HTMLTextAreaElement;
      expect(input.value).toBe("draft text");
      expect((screen.getByRole("combobox", { name: "composer.importance" }) as HTMLSelectElement).value).toBe("1");

      fireEvent.change(input, { target: { value: "draft text, more" } });
      fireEvent.change(screen.getByRole("combobox", { name: "composer.importance" }), { target: { value: "2" } });
      expect(onDraftChange).not.toHaveBeenCalled();
      vi.advanceTimersByTime(1_000);
      expect(onDraftChange).toHaveBeenCalledOnce();
      expect(onDraftChange).toHaveBeenCalledWith("draft text, more", 2, "draft text, more", expect.any(Number));

      fireEvent.click(screen.getByRole("button", { name: "composer.send" }));
      await vi.waitFor(() => expect(send).toHaveBeenCalledWith({ text: "draft text, more", html: "draft text, more", files: [], importance: 2, draftRevision: expect.any(Number) }));
    } finally {
      vi.useRealTimers();
    }
  });

  it("schedules instead of sending when a later time is chosen, and refuses a past time", async () => {
    const send = vi.fn(); const onSchedule = vi.fn().mockResolvedValue(undefined);
    render(<ChatComposer onSend={send} onSchedule={onSchedule} />);
    fireEvent.change(screen.getByRole("textbox", { name: "composer.label" }), { target: { value: "tomorrow" } });
    fireEvent.click(screen.getByRole("button", { name: "composer.sendLater" }));
    const when = screen.getByLabelText("composer.sendAt");
    fireEvent.change(when, { target: { value: "2000-01-01T09:00" } });
    fireEvent.click(screen.getByRole("button", { name: "composer.schedule" }));
    await screen.findByRole("alert");
    expect(onSchedule).not.toHaveBeenCalled();

    const future = new Date(Date.now() + 86_400_000);
    const local = new Date(future.getTime() - future.getTimezoneOffset() * 60_000).toISOString().slice(0, 16);
    fireEvent.change(when, { target: { value: local } });
    fireEvent.click(screen.getByRole("button", { name: "composer.schedule" }));
    await waitFor(() => expect(onSchedule).toHaveBeenCalledOnce());
    expect(onSchedule.mock.calls[0]![0]).toEqual({ text: "tomorrow", html: "tomorrow", files: [], importance: 0, draftRevision: expect.any(Number) });
    expect(send).not.toHaveBeenCalled();
  });

  it("attaches files dropped on the composer, unless attachments are off", () => {
    const file = new File(["x"], "photo.png", { type: "image/png" });
    const { unmount } = render(<ChatComposer onSend={vi.fn()} />);
    fireEvent.drop(screen.getByRole("form"), { dataTransfer: { files: [file] } });
    expect(screen.getByText("photo.png")).toBeTruthy();
    unmount();
    render(<ChatComposer onSend={vi.fn()} attachmentsEnabled={false} />);
    fireEvent.drop(screen.getByRole("form"), { dataTransfer: { files: [file] } });
    expect(screen.queryByText("photo.png")).toBeNull();
  });

  it("describes an attached image with alt text before sending (T-707)", async () => {
    const { altTextOf } = await import("../../api/altText");
    const image = new File(["x"], "chart.png", { type: "image/png" });
    const send = vi.fn();
    render(<ChatComposer onSend={send} />);
    fireEvent.drop(screen.getByRole("form"), { dataTransfer: { files: [image, new File(["y"], "notes.txt", { type: "text/plain" })] } });
    expect(screen.getAllByRole("button", { name: "files.addAltTextOf" })).toHaveLength(1);
    fireEvent.click(screen.getByRole("button", { name: "files.addAltTextOf" }));
    fireEvent.change(screen.getByLabelText("files.altText"), { target: { value: "Sales by month" } });
    fireEvent.keyDown(screen.getByLabelText("files.altText"), { key: "Enter", ctrlKey: true });
    fireEvent.click(screen.getByRole("button", { name: "files.altTextSave" }));
    await waitFor(() => expect(screen.getByRole("button", { name: "files.editAltTextOf" })).toBeTruthy());
    expect(altTextOf(image)).toBe("Sales by month");
    expect(send).not.toHaveBeenCalled(); // saving it is not sending (BUG-171)
  });

  it("saves a pending draft at once when the chat is left", () => {
    const onDraftChange = vi.fn();
    const { unmount } = render(<ChatComposer onSend={vi.fn()} onDraftChange={onDraftChange} />);
    fireEvent.change(screen.getByRole("textbox", { name: "composer.label" }), { target: { value: "unsaved" } });
    expect(onDraftChange).not.toHaveBeenCalled();
    unmount();
    expect(onDraftChange).toHaveBeenCalledWith("unsaved", 0, "unsaved", expect.any(Number));
  });

  it("empties when the draft was sent elsewhere, unless there is unsaved typing", () => {
    const { rerender } = render(<ChatComposer onSend={vi.fn()} onDraftChange={vi.fn()} initialHtml="sent elsewhere" draftClearedSignal={0} />);
    const box = screen.getByRole("textbox", { name: "composer.label" }) as HTMLTextAreaElement;
    expect(box.value).toBe("sent elsewhere");
    rerender(<ChatComposer onSend={vi.fn()} onDraftChange={vi.fn()} initialHtml="sent elsewhere" draftClearedSignal={1} />);
    expect(box.value).toBe("");

    fireEvent.change(box, { target: { value: "typing now" } });
    rerender(<ChatComposer onSend={vi.fn()} onDraftChange={vi.fn()} initialHtml="sent elsewhere" draftClearedSignal={2} />);
    expect(box.value).toBe("typing now");
  });

  it("sends once with Ctrl+Enter in the editor and also from the time field when scheduling", async () => {
    const onSend = vi.fn().mockResolvedValue(undefined);
    const onSchedule = vi.fn().mockResolvedValue(undefined);
    render(<ChatComposer onSend={onSend} onSchedule={onSchedule} />);
    const box = screen.getByRole("textbox", { name: "composer.label" });
    fireEvent.change(box, { target: { value: "now" } });
    fireEvent.keyDown(box, { key: "Enter", ctrlKey: true });
    await vi.waitFor(() => expect(onSend).toHaveBeenCalledTimes(1));

    fireEvent.change(box, { target: { value: "later" } });
    fireEvent.click(screen.getByRole("button", { name: "composer.sendLater" }));
    const at = screen.getByLabelText("composer.sendAt");
    fireEvent.change(at, { target: { value: "2099-01-01T09:00" } });
    fireEvent.keyDown(at, { key: "Enter", ctrlKey: true });
    await vi.waitFor(() => expect(onSchedule).toHaveBeenCalledTimes(1));
    expect(onSend).toHaveBeenCalledTimes(1);
  });

  it("writes in Markdown with its toolbar and preview, sends it formatted and remembers the mode (T-852)", async () => {
    localStorage.removeItem("bc.composeMode");
    const onSend = vi.fn().mockResolvedValue(undefined);
    const { unmount } = render(<ChatComposer onSend={onSend} />);
    fireEvent.click(screen.getByRole("button", { name: "composer.markdown.toMarkdown" }));
    expect(localStorage.getItem("bc.composeMode")).toBe("markdown");
    const box = screen.getByRole("textbox", { name: "composer.label" });
    fireEvent.change(box, { target: { value: "plan" } });
    (box as HTMLTextAreaElement).setSelectionRange(0, 4);
    fireEvent.click(screen.getByRole("button", { name: "composer.markdown.bold" }));
    expect((box as HTMLTextAreaElement).value).toBe("**plan**");
    fireEvent.click(screen.getByRole("checkbox", { name: "composer.markdown.preview" }));
    expect(screen.getByRole("region", { name: "composer.markdown.preview" }).innerHTML).toBe("<p><strong>plan</strong></p>");
    fireEvent.click(screen.getByRole("checkbox", { name: "composer.markdown.preview" }));
    fireEvent.keyDown(screen.getByRole("textbox", { name: "composer.label" }), { key: "Enter", ctrlKey: true });
    await vi.waitFor(() => expect(onSend).toHaveBeenCalledWith(expect.objectContaining({ text: "plan", html: "<p><strong>plan</strong></p>" })));
    unmount();
    render(<ChatComposer onSend={onSend} />);
    expect(screen.getByRole("button", { name: "composer.markdown.toRich" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "composer.markdown.toRich" }));
    expect(localStorage.getItem("bc.composeMode")).toBeNull();
  });

  it("mentions people chosen after @ while writing in Markdown, by keyboard or mouse (T-1048)", async () => {
    localStorage.setItem("bc.composeMode", "markdown");
    const onSend = vi.fn().mockResolvedValue(undefined);
    render(<ChatComposer onSend={onSend} mentionItems={[{ id: "1", label: "An" }, { id: "2", label: "An Bình" }, { id: "everyone", label: "Everyone" }]} />);
    const box = screen.getByRole<HTMLTextAreaElement>("textbox", { name: "composer.label" });
    const type = (value: string) => { fireEvent.change(box, { target: { value } }); };
    type("Hi @an");
    expect(screen.getAllByRole("option").map((option) => option.textContent)).toEqual(["An", "An Bình"]);
    fireEvent.keyDown(box, { key: "ArrowDown" });
    expect(box.getAttribute("aria-activedescendant")).toBe(screen.getByRole("option", { name: "An Bình" }).id);
    fireEvent.keyDown(box, { key: "Enter" });
    expect(box.value).toBe("Hi @An Bình ");
    expect(screen.queryByRole("listbox")).toBeNull();
    type("Hi @An Bình **@every");
    fireEvent.keyDown(box, { key: "Escape" });
    expect(screen.queryByRole("listbox")).toBeNull();
    type("Hi @An Bình and @");
    fireEvent.mouseDown(screen.getByRole("option", { name: "Everyone" }));
    fireEvent.keyDown(box, { key: "Enter", ctrlKey: true });
    await vi.waitFor(() => expect(onSend).toHaveBeenCalledWith(expect.objectContaining({ text: "Hi @An Bình and @Everyone",
      html: '<p>Hi <span data-type="mention" data-id="2">@An Bình</span> and <span data-type="mention" data-id="everyone">@Everyone</span></p>' })));
    // The next message begins without them: a name that is only typed mentions nobody.
    type("@An Bình went home");
    fireEvent.keyDown(box, { key: "Enter", ctrlKey: true });
    await vi.waitFor(() => expect(onSend).toHaveBeenLastCalledWith(expect.objectContaining({ html: "<p>@An Bình went home</p>" })));
    localStorage.removeItem("bc.composeMode");
  });

  it("keeps what is written when the mode is switched, and the lines of a draft (T-1048)", () => {
    localStorage.setItem("bc.composeMode", "markdown");
    render(<ChatComposer onSend={vi.fn()} initialHtml="<p>one<br><strong>two</strong></p>" />);
    const box = () => screen.getByRole<HTMLTextAreaElement>("textbox", { name: "composer.label" });
    expect(box().value).toBe("one\n**two**");
    fireEvent.change(box(), { target: { value: "one\n_two_" } });
    fireEvent.click(screen.getByRole("button", { name: "composer.markdown.toRich" }));
    expect(box().value).toBe("<p>one<br><em>two</em></p>");
    fireEvent.click(screen.getByRole("button", { name: "composer.markdown.toMarkdown" }));
    expect(box().value).toBe("one\n_two_");
    // A file pasted while writing in Markdown is attached.
    fireEvent.paste(box(), { clipboardData: { files: [new File(["x"], "plan.txt", { type: "text/plain" })], getData: () => "" } });
    expect(screen.getByText("plan.txt", { exact: false })).toBeTruthy();
    localStorage.removeItem("bc.composeMode");
  });

  it("suggests scheduling while the other person is outside their work hours, for when they are back (T-486)", async () => {
    const back = new Date(Date.now() + 10 * 3_600_000);
    back.setSeconds(0, 0);
    peer.current = { userId: "lan", outsideWorkHours: true, workResumesAt: back.toISOString() };
    const schedule = vi.fn().mockResolvedValue(undefined);
    render(<ChatComposer onSend={vi.fn()} onSchedule={schedule} suggestScheduleFor={{ userId: "lan", name: "Lan" }} />);
    expect(screen.queryByRole("note")).toBeNull();
    fireEvent.change(screen.getByRole("textbox"), { target: { value: "Can you check the report?" } });
    expect(screen.getByRole("note").textContent).toContain("composer.suggestSchedule");
    fireEvent.click(screen.getByRole("button", { name: "composer.suggestScheduleYes" }));
    expect(screen.queryByRole("note")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: /composer.schedule/ }));
    await waitFor(() => expect(schedule).toHaveBeenCalledWith(expect.objectContaining({ text: "Can you check the report?" }), back));
    peer.current = null;
  });

  it("does not suggest it within 30 minutes of their work hours, or once dismissed (T-486)", () => {
    peer.current = { userId: "lan", outsideWorkHours: true, workResumesAt: new Date(Date.now() + 20 * 60_000).toISOString() };
    const { unmount } = render(<ChatComposer onSend={vi.fn()} onSchedule={vi.fn()} suggestScheduleFor={{ userId: "lan", name: "Lan" }} />);
    fireEvent.change(screen.getByRole("textbox"), { target: { value: "Hi" } });
    expect(screen.queryByRole("note")).toBeNull();
    unmount();
    peer.current = { userId: "lan", outsideWorkHours: true, workResumesAt: new Date(Date.now() + 5 * 3_600_000).toISOString() };
    render(<ChatComposer onSend={vi.fn()} onSchedule={vi.fn()} suggestScheduleFor={{ userId: "lan", name: "Lan" }} />);
    fireEvent.change(screen.getByRole("textbox"), { target: { value: "Hi" } });
    fireEvent.click(screen.getByRole("button", { name: "composer.suggestScheduleNo" }));
    expect(screen.queryByRole("note")).toBeNull();
    peer.current = null;
  });

  it("does not suggest it when turned off in Settings (T-487)", () => {
    peer.current = { userId: "lan", outsideWorkHours: true, workResumesAt: new Date(Date.now() + 5 * 3_600_000).toISOString() };
    const before = useSession.getState().settings;
    useSession.setState({ settings: { ...before, scheduleSendSuggestions: false } });
    render(<ChatComposer onSend={vi.fn()} onSchedule={vi.fn()} suggestScheduleFor={{ userId: "lan", name: "Lan" }} />);
    fireEvent.change(screen.getByRole("textbox"), { target: { value: "Hi" } });
    expect(screen.queryByRole("note")).toBeNull();
    useSession.setState({ settings: before });
    peer.current = null;
  });

  it("does not suggest it when the messaging policy turns it off (T-488)", () => {
    peer.current = { userId: "lan", outsideWorkHours: true, workResumesAt: new Date(Date.now() + 5 * 3_600_000).toISOString() };
    const before = useSession.getState().me;
    useSession.setState({ me: { ...(before ?? {}), scheduleSendSuggestions: false } as never });
    render(<ChatComposer onSend={vi.fn()} onSchedule={vi.fn()} suggestScheduleFor={{ userId: "lan", name: "Lan" }} />);
    fireEvent.change(screen.getByRole("textbox"), { target: { value: "Hi" } });
    expect(screen.queryByRole("note")).toBeNull();
    useSession.setState({ me: before });
    peer.current = null;
  });
});
