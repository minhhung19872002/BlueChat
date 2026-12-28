import { useSession } from "../../store/session";
import { readFileSync } from "node:fs";
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { ChatMessage } from "../../api/types";
import { ChannelPosts, type ChannelPostView } from "./ChannelPosts";
import type { PostDraft } from "./useKeptDraft";
import { PersonCardProvider } from "../../presence/PersonCard";

vi.mock("../../api/client", () => ({
  ApiError: class ApiError extends Error {
    constructor(public readonly status: number, public readonly code: string, public readonly title: string) { super(code); }
  },
}));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string, values?: Record<string, unknown>) => values?.count !== undefined ? `${key}:${String(values.count)}` : key, i18n: { language: "en" } }) }));
vi.mock("../chat/RichEditor", () => import("../chat/richEditorStub"));
const fileObjectUrl = vi.fn();
const fileBlob = vi.fn();
vi.mock("../../api/tus", () => ({ fileObjectUrl: (id: string) => fileObjectUrl(id), fileBlob: (id: string) => fileBlob(id) }));
afterEach(cleanup);

const message = (id: string, senderId: string, bodyText: string, extra: Partial<ChatMessage> = {}): ChatMessage => ({
  id, conversationId: "p", sequence: 1, changeSequence: 1, senderId, clientMessageId: id, kind: 0, bodyHtml: "", bodyText, importance: 0, event: null,
  reactions: [], sentAt: "2026-11-29T08:00:00Z", editedAt: null, isDeleted: false, replyTo: null, forwarded: null, mentions: [], attachments: [], ...extra,
});
const posts: ChannelPostView[] = [
  { postId: "p1", subject: "Plan", post: message("m1", "ann", "First post"), replyCount: 3, replies: [message("r2", "ben", "Second reply"), message("r3", "ann", "", { isDeleted: true })] },
  { postId: "p2", subject: null, post: message("m2", "ben", "Older post"), replyCount: 0, replies: [] },
];
const base = { loading: false, nameOf: (id: string) => id.toUpperCase(), formatTime: () => "today", canPost: true, onShowAllReplies: vi.fn(), onOrderChange: vi.fn() };

describe("channel posts", () => {
  it("puts the cursor in the box when a reply is started, not when a kept draft opens it (BUG-346)", () => {
    render(<ChannelPosts {...base} posts={posts.slice(0, 1)} newestFirst onPost={vi.fn()} onReply={vi.fn()} />);
    fireEvent.click(document.querySelector("[data-action='reply']")!);
    expect(document.activeElement).toBe(screen.getByLabelText("posts.replyLabel"));
  });

  it("draws code, quotes and highlights in a post and a reply as in a chat (BUG-269)", () => {
    const style = document.head.appendChild(document.createElement("style"));
    style.textContent = readFileSync("src/modules/chat/RichEditor.css", "utf8");
    try {
      const code = { bodyHtml: "<pre><code>a long line</code></pre>" };
      render(<ChannelPosts {...base} posts={[{ postId: "p1", subject: "Plan", post: message("m1", "ann", "x", code), replyCount: 1, replies: [message("r2", "ben", "x", code)] }]}
        newestFirst onPost={vi.fn()} onReply={vi.fn()} />);
      const boxes = [...document.querySelectorAll("pre")];
      expect(boxes).toHaveLength(2);
      for (const box of boxes) expect(getComputedStyle(box).overflowX).toBe("auto");
    } finally { style.remove(); }
  });

  it("offers praise as a new post from the post composer (T-538)", () => {
    const onPraise = vi.fn();
    render(<ChannelPosts {...base} posts={posts} newestFirst onPost={vi.fn()} onReply={vi.fn()} onPraise={onPraise} />);
    fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    fireEvent.click(screen.getByRole("button", { name: "praise.title" }));
    expect(onPraise).toHaveBeenCalled();
  });

  it("opens the reading view of a post or a reply, not of a deleted one (T-355)", async () => {
    render(<ChannelPosts {...base} posts={posts} newestFirst onPost={vi.fn()} onReply={vi.fn()} />);
    const first = screen.getByRole("article", { name: "Plan" });
    expect(within(first).getAllByRole("button", { name: "reading.open" })).toHaveLength(2);
    fireEvent.click(within(first).getAllByRole("button", { name: "reading.open" })[1]!);
    expect(await screen.findByRole("dialog", { name: "reading.title" })).toBeTruthy();
    expect(screen.getAllByText("Second reply").length).toBeGreaterThan(1);
  });

  it("opens a post's whole conversation in a new window, from the post only (T-752)", () => {
    const onOpenInWindow = vi.fn();
    render(<ChannelPosts {...base} posts={posts} newestFirst onPost={vi.fn()} onReply={vi.fn()} onOpenInWindow={onOpenInWindow} />);
    const first = screen.getByRole("article", { name: "Plan" });
    const buttons = within(first).getAllByRole("button", { name: "posts.openInWindow" });
    expect(buttons).toHaveLength(1);
    fireEvent.click(buttons[0]!);
    expect(onOpenInWindow).toHaveBeenCalledWith("p1");
  });

  it("copies a link to a post, and to a reply (T-354, T-440)", async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, "clipboard", { value: { writeText }, configurable: true });
    render(<ChannelPosts {...base} posts={posts} newestFirst onPost={vi.fn()} onReply={vi.fn()}
      postLink={(id, reply) => `https://chat.test/teams?post=${id}${reply ? `&reply=${reply}` : ""}`} />);
    const first = screen.getByRole("article", { name: "Plan" });
    const copy = within(first).getAllByRole("button", { name: "chat.copyLink" });
    expect(copy).toHaveLength(2); // the post and its live reply, not the deleted one
    fireEvent.click(copy[0]!);
    expect((await within(first).findAllByRole("status"))[0]!.textContent).toBe("chat.linkCopied");
    expect(writeText).toHaveBeenCalledWith("https://chat.test/teams?post=p1");
    fireEvent.click(copy[1]!);
    await vi.waitFor(() => expect(writeText).toHaveBeenLastCalledWith(expect.stringMatching(/^https:\/\/chat\.test\/teams\?post=p1&reply=.+/)));
  });

  it("copies a link to a post from its image too (T-492)", async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, "clipboard", { value: { writeText }, configurable: true });
    fileObjectUrl.mockResolvedValue("blob:photo");
    const withImage: ChannelPostView[] = [{ postId: "p3", subject: "Photo", replyCount: 0, replies: [],
      post: message("m3", "ann", "Look", { attachments: [{ fileId: "f", name: "photo.png", size: 10, contentType: "image/png", inline: true }] }) }];
    render(<ChannelPosts {...base} posts={withImage} newestFirst onPost={vi.fn()} onReply={vi.fn()}
      postLink={(id) => `https://chat.test/teams?post=${id}`} />);
    fireEvent.contextMenu(await screen.findByAltText("photo.png"));
    fireEvent.click(screen.getByRole("menuitem", { name: "chat.copyLink" }));
    await waitFor(() => expect(writeText).toHaveBeenCalledWith("https://chat.test/teams?post=p3"));
  });

  it("opens a Markdown file from a post beside the channel's posts (T-824)", async () => {
    fileBlob.mockResolvedValue(new Blob(["# Agenda"]));
    const withFile: ChannelPostView[] = [{ postId: "p4", subject: "Agenda", replyCount: 0, replies: [],
      post: message("m4", "ann", "Read this", { attachments: [{ fileId: "md", name: "agenda.md", size: 10, contentType: "text/markdown", inline: false }] }) }];
    render(<ChannelPosts {...base} posts={withFile} newestFirst onPost={vi.fn()} onReply={vi.fn()} />);
    fireEvent.click(screen.getByRole("button", { name: "files.beside.open" }));
    const pane = await screen.findByRole("complementary", { name: "files.beside.pane" });
    expect(await within(pane).findByRole("heading", { name: "Agenda" })).toBeTruthy();
    // The posts stay beside it.
    expect(screen.getByRole("article", { name: "Agenda" })).toBeTruthy();
    fireEvent.click(within(pane).getByRole("button", { name: "files.beside.close" }));
    expect(screen.queryByRole("complementary", { name: "files.beside.pane" })).toBeNull();
  });

  it("saves a channel message for oneself (T-027)", async () => {
    const onSave = vi.fn().mockResolvedValue(undefined);
    render(<ChannelPosts {...base} posts={posts} newestFirst onPost={vi.fn()} onReply={vi.fn()} onSave={onSave} />);
    const first = screen.getByRole("article", { name: "Plan" });
    // The post and its live reply can be saved; the deleted reply cannot.
    expect(within(first).getAllByRole("button", { name: "posts.save" })).toHaveLength(2);
    fireEvent.click(within(first).getAllByRole("button", { name: "posts.save" })[0]!);
    await waitFor(() => expect(onSave).toHaveBeenCalledWith("p1", "m1"));
    expect(await within(first).findByRole("button", { name: "posts.saved" })).toBeTruthy();
  });

  it("lets the author add and remove channels of their post (T-080)", async () => {
    const load = vi.fn().mockResolvedValue(["here", "c9"]);
    const save = vi.fn().mockResolvedValue(undefined);
    render(<ChannelPosts {...base} posts={posts} newestFirst onPost={vi.fn()} onReply={vi.fn()} currentUserId="ann"
      otherChannels={[{ id: "c9", label: "News · Readers" }, { id: "c7", label: "Ideas · Readers" }]}
      postChannels={{ thisChannel: { id: "here", label: "This channel" }, load, save }} />);
    expect(screen.getAllByRole("button", { name: "posts.channels" })).toHaveLength(1);
    fireEvent.click(screen.getByRole("button", { name: "posts.channels" }));
    await waitFor(() => expect(load).toHaveBeenCalledWith("p1"));
    const form = await screen.findByRole("form", { name: "posts.channels" });
    expect((within(form).getByLabelText("News · Readers") as HTMLInputElement).checked).toBe(true);
    fireEvent.click(within(form).getByLabelText("News · Readers"));
    fireEvent.click(within(form).getByLabelText("Ideas · Readers"));
    fireEvent.click(within(form).getByRole("button", { name: "posts.saveEdit" }));
    await waitFor(() => expect(save).toHaveBeenCalledWith("p1", ["here", "c7"]));
    await waitFor(() => expect(screen.queryByRole("form", { name: "posts.channels" })).toBeNull());
  });

  it("shows posts with subject, author, newest replies, deleted replies and a link to every reply", () => {
    const onShowAllReplies = vi.fn();
    render(<ChannelPosts {...base} posts={posts} newestFirst onPost={vi.fn()} onReply={vi.fn()} onShowAllReplies={onShowAllReplies} />);
    const first = screen.getByRole("article", { name: "Plan" });
    expect(within(first).getByText("First post")).toBeTruthy();
    expect(within(first).getByText("Second reply")).toBeTruthy();
    expect(within(first).getByText("posts.deleted")).toBeTruthy();
    fireEvent.click(within(first).getByRole("button", { name: "posts.showReplies:3" }));
    expect(onShowAllReplies).toHaveBeenCalledWith("p1");
    expect(screen.getAllByRole("article").map((item) => item.getAttribute("aria-label"))).toEqual(["Plan", "posts.untitled"]);
  });

  it("puts newest posts at the bottom when asked, with the composer below them", () => {
    render(<ChannelPosts {...base} posts={posts} newestFirst={false} onPost={vi.fn()} onReply={vi.fn()} />);
    expect(screen.getAllByRole("article").map((item) => item.getAttribute("aria-label"))).toEqual(["posts.untitled", "Plan"]);
  });

  it("starts a post with an optional subject and replies with Ctrl+Enter", async () => {
    const onPost = vi.fn().mockResolvedValue(undefined);
    const onReply = vi.fn().mockResolvedValue(undefined);
    render(<ChannelPosts {...base} posts={posts} newestFirst onPost={onPost} onReply={onReply} />);
    fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    fireEvent.change(screen.getByRole("textbox", { name: "posts.message" }), { target: { value: "  Hello team  " } });
    fireEvent.click(screen.getByRole("button", { name: "posts.publish" }));
    await waitFor(() => expect(onPost).toHaveBeenCalledWith(null, "Hello team", null, [], [], "  Hello team  "));
    expect(screen.queryByRole("textbox", { name: "posts.message" })).toBeNull();

    const second = screen.getByRole("article", { name: "posts.untitled" });
    fireEvent.click(within(second).getByRole("button", { name: "posts.reply" }));
    const reply = within(second).getByRole("textbox", { name: "posts.replyLabel" });
    fireEvent.change(reply, { target: { value: "Thanks" } });
    fireEvent.keyDown(reply, { key: "Enter", ctrlKey: true });
    await waitFor(() => expect(onReply).toHaveBeenCalledWith("p2", "Thanks", "Thanks"));
  });

  it("lets a team owner delete others' messages, never restore them (T-630)", () => {
    const onOwnerDelete = vi.fn().mockResolvedValue(undefined);
    render(<ChannelPosts {...base} posts={posts} newestFirst currentUserId="ann" onPost={vi.fn()} onReply={vi.fn()} onOwnerDelete={onOwnerDelete} />);
    const first = screen.getByRole("article", { name: "Plan" });
    // Ben's reply gets a delete; Ann's own post and her deleted reply do not (owner deletion is for others' messages).
    fireEvent.click(within(first).getByRole("button", { name: "posts.delete" }));
    expect(onOwnerDelete).toHaveBeenCalledWith("p1", "r2");
    expect(within(first).queryByRole("button", { name: "posts.restore" })).toBeNull();
  });

  it("deletes a bot's reply when the messaging policy allows it (T-631)", () => {
    const onBotDelete = vi.fn().mockResolvedValue(undefined);
    const withBot: ChannelPostView[] = [{ ...posts[1]!, replyCount: 1, replies: [message("b1", "ann", "All green", { byApp: true, via: "HelpBot" })] }];
    render(<ChannelPosts {...base} posts={withBot} newestFirst currentUserId="ann" onPost={vi.fn()} onReply={vi.fn()} onBotDelete={onBotDelete} />);
    // Only the app's reply offers Delete, though it is written under Ann (who added the app).
    fireEvent.click(screen.getByRole("button", { name: "posts.delete" }));
    expect(onBotDelete).toHaveBeenCalledWith("p2", "b1");
  });

  it("edits, deletes and restores only the user's own messages and likes any message", async () => {
    const onEdit = vi.fn().mockResolvedValue(undefined);
    const onDelete = vi.fn().mockResolvedValue(undefined);
    const onReact = vi.fn().mockResolvedValue(undefined);
    const liked = { ...posts[1]!, post: message("m2", "ben", "Older post", { reactions: [{ emoji: "👍", userIds: ["ann"] }] }) };
    render(<ChannelPosts {...base} posts={[posts[0]!, liked]} newestFirst currentUserId="ann" onPost={vi.fn()} onReply={vi.fn()}
      onEdit={onEdit} onDelete={onDelete} onReact={onReact} />);
    const first = screen.getByRole("article", { name: "Plan" });
    // Ann's post and her deleted reply have actions; Ben's reply only a like.
    expect(within(first).getAllByRole("button", { name: "posts.edit" })).toHaveLength(1);
    fireEvent.click(within(first).getByRole("button", { name: "posts.restore" }));
    expect(onDelete).toHaveBeenCalledWith("p1", "r3", false);
    fireEvent.click(within(first).getByRole("button", { name: "posts.delete" }));
    expect(onDelete).toHaveBeenCalledWith("p1", "m1", true);

    fireEvent.click(within(first).getByRole("button", { name: "posts.edit" }));
    const editor = within(first).getByRole("textbox", { name: "posts.editLabel" });
    // Plain text opens as editor HTML, so the edit keeps formatting and mentions.
    expect((editor as HTMLTextAreaElement).value).toBe("<p>First post</p>");
    fireEvent.change(editor, { target: { value: "First post, revised" } });
    fireEvent.click(within(first).getByRole("button", { name: "posts.saveEdit" }));
    await waitFor(() => expect(onEdit).toHaveBeenCalledWith("p1", "m1", "First post, revised", "First post, revised"));

    const second = screen.getByRole("article", { name: "posts.untitled" });
    expect(within(second).queryByRole("button", { name: "posts.edit" })).toBeNull();
    const like = within(second).getByRole("button", { name: "posts.like" });
    expect(like.getAttribute("aria-pressed")).toBe("true");
    fireEvent.click(like);
    expect(onReact).toHaveBeenCalledWith("p2", "m2", "👍", false);
  });

  it("reacts with any emoji from a post's reactions and takes one back from its chip (T-424)", async () => {
    const onReact = vi.fn().mockResolvedValue(undefined);
    const liked = { ...posts[1]!, post: message("m2", "ben", "Older post", { reactions: [{ emoji: "👍", userIds: ["ann"] }] }) };
    render(<ChannelPosts {...base} posts={[liked]} newestFirst currentUserId="ann" onPost={vi.fn()} onReply={vi.fn()} onReact={onReact} />);
    const post = screen.getByRole("article", { name: "posts.untitled" });
    const open = within(post).getByRole("button", { name: "chat.addReaction" });
    fireEvent.click(open); // from the keyboard (no pointer detail): the first emoji takes the focus
    const group = within(post).getByRole("group", { name: "chat.addReaction" });
    expect(document.activeElement).toBe(within(group).getAllByRole("button")[0]);
    fireEvent.click(within(group).getAllByRole("button")[1]!);
    expect(onReact).toHaveBeenCalledWith("p2", "m2", "❤️", true);
    expect(within(post).queryByRole("group", { name: "chat.addReaction" })).toBeNull();
    const chip = within(post).getByRole("button", { name: "chat.reactionWho" });
    // Pointing at it shows who reacted (T-425, T-470).
    fireEvent.mouseEnter(chip);
    expect(await screen.findByText("chat.you")).toBeTruthy();
    expect(chip.getAttribute("aria-pressed")).toBe("true");
    fireEvent.click(chip);
    expect(onReact).toHaveBeenLastCalledWith("p2", "m2", "👍", false);
    // "Customize default reactions" (T-428): Settings is asked for, the choice closes.
    const customize = vi.fn();
    window.addEventListener("bc:customize-reactions", customize);
    fireEvent.click(open);
    fireEvent.click(within(post).getByRole("button", { name: "chat.customizeReactions" }));
    expect(customize).toHaveBeenCalledTimes(1);
    expect(within(post).queryByRole("group", { name: "chat.addReaction" })).toBeNull();
    window.removeEventListener("bc:customize-reactions", customize);
  });

  it("shows an app's answer as the app's, which the person it is stored under cannot edit or delete (T-211)", () => {
    const answer = message("r9", "ann", "pong", { via: "Echo", byApp: true });
    render(<ChannelPosts {...base} posts={[{ postId: "p9", subject: "Ping", post: message("m9", "ben", "@Echo ping"), replyCount: 1, replies: [answer] }]}
      newestFirst onPost={vi.fn()} onReply={vi.fn()} currentUserId="ann" onEdit={vi.fn()} onDelete={vi.fn()} />);
    const post = screen.getByRole("article", { name: "Ping" });
    expect(within(post).getByText("Echo", { selector: "strong" })).toBeTruthy();
    expect(within(post).getByText("chat.appBadge")).toBeTruthy();
    expect(within(post).queryByText("ANN")).toBeNull();
    expect(within(post).queryByRole("button", { name: "posts.edit" })).toBeNull();
    expect(within(post).queryByRole("button", { name: "posts.delete" })).toBeNull();
  });

  it("shows an incoming webhook's message as its owner's, via the webhook, and theirs to edit (D48)", () => {
    const posted = message("r8", "ann", "Deploy started", { via: "CI" });
    render(<ChannelPosts {...base} posts={[{ postId: "p8", subject: "Builds", post: message("m8", "ben", "builds"), replyCount: 1, replies: [posted] }]}
      newestFirst onPost={vi.fn()} onReply={vi.fn()} currentUserId="ann" onEdit={vi.fn()} onDelete={vi.fn()} />);
    const post = screen.getByRole("article", { name: "Builds" });
    expect(within(post).getByText("ANN", { selector: "strong" })).toBeTruthy();
    expect(within(post).getByText("chat.via")).toBeTruthy();
    expect(within(post).getByRole("button", { name: "posts.edit" })).toBeTruthy();
  });

  it("pins and unpins posts when I may, and only marks pinned ones otherwise (T-736)", async () => {
    const onPin = vi.fn().mockResolvedValue(undefined);
    const { unmount } = render(<ChannelPosts {...base} posts={posts} newestFirst onPost={vi.fn()} onReply={vi.fn()} onPin={onPin} pinnedIds={new Set(["p1"])} />);
    fireEvent.click(screen.getByRole("button", { name: "posts.unpin" }));
    expect(onPin).toHaveBeenCalledWith("p1", false);
    fireEvent.click(screen.getByRole("button", { name: "posts.pin" }));
    expect(onPin).toHaveBeenCalledWith("p2", true);
    unmount();
    render(<ChannelPosts {...base} posts={posts} newestFirst onPost={vi.fn()} onReply={vi.fn()} pinnedIds={new Set(["p1"])} />);
    expect(screen.queryByRole("button", { name: "posts.pin" })).toBeNull();
    expect(screen.getAllByText("posts.pinned")).toHaveLength(1);
  });

  it("follows and stops following a post", async () => {
    const onFollow = vi.fn().mockResolvedValue(undefined);
    render(<ChannelPosts {...base} posts={[{ ...posts[0]!, following: true }, posts[1]!]} newestFirst onPost={vi.fn()} onReply={vi.fn()} onFollow={onFollow} />);
    fireEvent.click(screen.getByRole("button", { name: "posts.following" }));
    expect(onFollow).toHaveBeenCalledWith("p1", false);
    fireEvent.click(screen.getByRole("button", { name: "posts.follow" }));
    expect(onFollow).toHaveBeenCalledWith("p2", true);
  });

  it("posts an announcement with a headline and colour, and shows its banner", async () => {
    const onPost = vi.fn().mockResolvedValue(undefined);
    const announced = { ...posts[1]!, subject: "Holiday", announcementColor: "teal" };
    render(<ChannelPosts {...base} posts={[announced]} newestFirst onPost={onPost} onReply={vi.fn()} />);
    expect(screen.getByRole("heading", { name: /Holiday/ }).className).toContain("bc-banner-teal");
    fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    fireEvent.click(screen.getByRole("checkbox", { name: "posts.announcement" }));
    fireEvent.click(screen.getByRole("radio", { name: "posts.color.red" }));
    fireEvent.change(screen.getByRole("textbox", { name: "posts.message" }), { target: { value: "Office closed" } });
    const publish = screen.getByRole("button", { name: "posts.publish" });
    expect((publish as HTMLButtonElement).disabled).toBe(true);
    fireEvent.change(screen.getByRole("textbox", { name: "posts.headline" }), { target: { value: "Closed" } });
    fireEvent.click(publish);
    await waitFor(() => expect(onPost).toHaveBeenCalledWith("Closed", "Office closed", "red", [], [], "Office closed"));
  });

  it("uploads an image for an announcement's banner and shows it (T-079)", async () => {
    fileObjectUrl.mockResolvedValue("blob:banner");
    const onPost = vi.fn().mockResolvedValue(undefined);
    const onUpload = vi.fn().mockResolvedValue("img1");
    const pictured = { ...posts[1]!, subject: "Party", announcementColor: "blue", announcementImageId: "f1" };
    render(<ChannelPosts {...base} posts={[pictured]} newestFirst onPost={onPost} onReply={vi.fn()} onUpload={onUpload} />);
    await waitFor(() => expect(screen.getByRole("heading", { name: /Party/ }).getAttribute("style")).toContain("blob:banner"));
    expect(fileObjectUrl).toHaveBeenCalledWith("f1");
    fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    fireEvent.click(screen.getByRole("checkbox", { name: "posts.announcement" }));
    const image = new File([new Uint8Array([0x89, 0x50])], "party.png", { type: "image/png" });
    fireEvent.change(screen.getByLabelText("posts.bannerImage"), { target: { files: [image] } });
    expect(await screen.findByText(/party\.png/)).toBeTruthy();
    fireEvent.change(screen.getByRole("textbox", { name: "posts.headline" }), { target: { value: "Party" } });
    fireEvent.change(screen.getByRole("textbox", { name: "posts.message" }), { target: { value: "Friday" } });
    fireEvent.click(screen.getByRole("button", { name: "posts.publish" }));
    await waitFor(() => expect(onPost).toHaveBeenCalledWith("Party", "Friday", "blue", [], [], "Friday", "img1"));
  });

  it("cross-posts to chosen channels, an announcement too (T-1003)", async () => {
    const onPost = vi.fn().mockResolvedValue(undefined);
    render(<ChannelPosts {...base} posts={[]} newestFirst onPost={onPost} onReply={vi.fn()} otherChannels={[{ id: "c9", label: "News · Readers" }]} />);
    fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    fireEvent.click(screen.getByRole("checkbox", { name: "posts.crossPost" }));
    fireEvent.click(screen.getByRole("checkbox", { name: "News · Readers" }));
    fireEvent.change(screen.getByRole("textbox", { name: "posts.message" }), { target: { value: "Everywhere" } });
    fireEvent.click(screen.getByRole("checkbox", { name: "posts.announcement" }));
    // Microsoft Learn "Communicate in channels": "you can cross-post an announcement or message".
    fireEvent.change(screen.getByRole("textbox", { name: "posts.headline" }), { target: { value: "Party" } });
    fireEvent.click(screen.getByRole("button", { name: "posts.publish" }));
    await waitFor(() => expect(onPost).toHaveBeenCalledWith("Party", "Everywhere", "blue", ["c9"], [], "Everywhere"));
    await waitFor(() => fireEvent.click(screen.getByRole("button", { name: "posts.start" })));
    fireEvent.click(screen.getByRole("checkbox", { name: "posts.crossPost" }));
    fireEvent.click(screen.getByRole("checkbox", { name: "News · Readers" }));
    fireEvent.change(screen.getByRole("textbox", { name: "posts.message" }), { target: { value: "Everywhere" } });
    fireEvent.click(screen.getByRole("button", { name: "posts.publish" }));
    await waitFor(() => expect(onPost).toHaveBeenCalledWith(null, "Everywhere", null, ["c9"], [], "Everywhere"));
  });

  it("says that files do not go to several channels instead of leaving channels out (T-1003)", async () => {
    const onPost = vi.fn().mockResolvedValue(undefined);
    render(<ChannelPosts {...base} posts={[]} newestFirst onPost={onPost} onReply={vi.fn()} onUpload={vi.fn(async () => "f1")} otherChannels={[{ id: "c9", label: "News · Readers" }]} />);
    fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    fireEvent.click(screen.getByRole("checkbox", { name: "posts.crossPost" }));
    fireEvent.click(screen.getByRole("checkbox", { name: "News · Readers" }));
    fireEvent.change(document.querySelector<HTMLInputElement>(".bc-post-attach input")!, { target: { files: [new File(["x"], "plan.txt")] } });
    expect(await screen.findByText("posts.crossPostNoFiles")).toBeTruthy();
    expect(screen.getByRole<HTMLButtonElement>("button", { name: "posts.publish" }).disabled).toBe(true);
    fireEvent.click(screen.getByRole("checkbox", { name: "posts.crossPost" }));
    fireEvent.click(screen.getByRole("button", { name: "posts.publish" }));
    await waitFor(() => expect(onPost).toHaveBeenCalledWith(null, "", null, [], ["f1"], ""));
  });

  it("offers a poll and praise in the threads layout and shows a headline there (T-1003)", () => {
    const [onCreatePoll, onPraise] = [vi.fn(), vi.fn()];
    render(<ChannelPosts {...base} layout="threads" newestFirst={false} posts={[{ ...posts[1]!, subject: "Party", announcementColor: "teal" }]} onPost={vi.fn()} onReply={vi.fn()} onCreatePoll={onCreatePoll} onPraise={onPraise} />);
    fireEvent.click(screen.getByRole("button", { name: "poll.new" }));
    fireEvent.click(screen.getByRole("button", { name: "praise.title" }));
    expect(onCreatePoll).toHaveBeenCalledOnce();
    expect(onPraise).toHaveBeenCalledOnce();
    expect(screen.getByText("Party").className).toContain("bc-banner-teal");
  });

  it("posts while a file is still uploading and carries it once it is in; a failed upload says so (T-315)", async () => {
    const onPost = vi.fn().mockResolvedValue(undefined);
    let finish: (id: string) => void = () => undefined;
    const onUpload = vi.fn().mockImplementationOnce(() => new Promise((resolve) => { finish = resolve; }))
      .mockImplementationOnce(() => Promise.reject(new Error("network")));
    render(<ChannelPosts {...base} posts={[]} newestFirst onPost={onPost} onReply={vi.fn()} onUpload={onUpload} />);
    fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    const input = document.querySelector<HTMLInputElement>(".bc-post-attach input")!;
    fireEvent.change(input, { target: { files: [new File(["x"], "big.mp4", { type: "video/mp4" })] } });
    expect(screen.getByText("posts.uploadingFile")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "posts.publish" }));
    expect(onPost).not.toHaveBeenCalled();
    finish("f9");
    await waitFor(() => expect(onPost).toHaveBeenCalledWith(null, "", null, [], ["f9"], ""));

    fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    fireEvent.change(document.querySelector<HTMLInputElement>(".bc-post-attach input")!, { target: { files: [new File(["x"], "bad.txt")] } });
    expect(await screen.findByText("posts.uploadFailed")).toBeTruthy();
  });

  it("frees the boxes while files upload: another message goes first, a failed upload is tried again or given up (T-1035)", async () => {
    const onPost = vi.fn().mockResolvedValue(undefined);
    const onReply = vi.fn().mockResolvedValue(undefined);
    const uploads: { ok: (id: string) => void; no: () => void }[] = [];
    const onUpload = vi.fn(() => new Promise<string>((ok, no) => { uploads.push({ ok, no: () => no(new Error("network")) }); }));
    render(<ChannelPosts {...base} posts={posts} newestFirst onPost={onPost} onReply={onReply} onUpload={onUpload} />);
    const big = { target: { files: [new File(["x"], "big.mp4", { type: "video/mp4" })] } };

    // A new post: the composer closes, the post waits in a line of its own and goes once the file is in.
    fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    fireEvent.change(screen.getByRole("textbox", { name: "posts.subject" }), { target: { value: "Demo" } });
    fireEvent.change(document.querySelector<HTMLInputElement>(".bc-post-new .bc-post-attach input")!, big);
    fireEvent.click(screen.getByRole("button", { name: "posts.publish" }));
    expect(screen.queryByRole("button", { name: "posts.publish" })).toBeNull();
    expect(screen.getByRole("list", { name: "posts.sending" }).textContent).toContain("Demo");
    await act(async () => { uploads[0]!.no(); });
    expect(onPost).not.toHaveBeenCalled();
    expect(screen.getByRole("list", { name: "posts.sending" }).textContent).toContain("posts.uploadFailed");
    fireEvent.click(screen.getByRole("button", { name: "posts.sendAgain" }));
    expect(onUpload).toHaveBeenCalledTimes(2);
    await act(async () => { uploads[1]!.ok("f1"); });
    expect(onPost).toHaveBeenCalledWith("Demo", "", null, [], ["f1"], "");
    expect(screen.queryByRole("list", { name: "posts.sending" })).toBeNull();

    // A reply: what is written next goes first.
    fireEvent.click(screen.getAllByRole("button", { name: "posts.reply" })[0]!);
    fireEvent.change(document.querySelector<HTMLInputElement>(".bc-post-reply .bc-post-attach input")!, big);
    fireEvent.click(screen.getByRole("button", { name: "posts.sendReply" }));
    const box = screen.getByRole("textbox", { name: "posts.replyLabel" });
    fireEvent.change(box, { target: { value: "video in a minute" } });
    fireEvent.click(screen.getByRole("button", { name: "posts.sendReply" }));
    await waitFor(() => expect(onReply).toHaveBeenCalledTimes(1));
    expect(onReply.mock.calls[0]![1]).toBe("video in a minute");
    await act(async () => { uploads[2]!.no(); });
    fireEvent.click(screen.getByRole("button", { name: "posts.giveUp" }));
    expect(screen.queryByRole("list", { name: "posts.sending" })).toBeNull();
    expect(onReply).toHaveBeenCalledTimes(1);
  });

  it("frees the reply box at once: what is typed meanwhile is kept and goes next, a refused reply comes back (BUG-173)", async () => {
    const answers: { ok: () => void; no: () => void }[] = [];
    const onReply = vi.fn(() => new Promise<void>((resolve, reject) => { answers.push({ ok: resolve, no: () => reject(new Error("offline")) }); }));
    render(<ChannelPosts {...base} posts={posts} newestFirst onPost={vi.fn()} onReply={onReply} />);
    fireEvent.click(screen.getAllByRole("button", { name: "posts.reply" })[0]!);
    const box = screen.getByRole("textbox", { name: "posts.replyLabel" }) as HTMLTextAreaElement;
    const write = (value: string) => { fireEvent.change(box, { target: { value } }); };
    write("one");
    fireEvent.keyDown(box, { key: "Enter" });
    expect(box.value).toBe("");
    write("two");
    await waitFor(() => expect(onReply).toHaveBeenCalledTimes(1));
    answers[0]!.ok();
    await waitFor(() => expect(box.value).toBe("two")); // sending the first did not wipe it
    fireEvent.keyDown(box, { key: "Enter" });
    write("thr");
    await waitFor(() => expect(onReply).toHaveBeenCalledTimes(2));
    answers[1]!.no();
    await screen.findByRole("alert");
    expect(box.value).toBe("two\nthr");
  });

  it("opens what was written and not sent, keeps it when closed and forgets it once posted or thrown away (T-943)", async () => {
    const kept = new Map<string | null, PostDraft>([[null, { subject: "Plan B", text: "half", html: "half" }], ["p2", { subject: "", text: "an answer", html: "an answer" }]]);
    const drafts = { ready: true, of: (id: string | null) => kept.get(id) ?? null, save: vi.fn((id: string | null, draft: PostDraft) => { kept.set(id, draft); }) };
    const onPost = vi.fn().mockResolvedValue(undefined);
    render(<ChannelPosts {...base} posts={posts} drafts={drafts} newestFirst onPost={onPost} onReply={vi.fn()} />);
    expect((screen.getByRole("textbox", { name: "posts.replyLabel" }) as HTMLTextAreaElement).value).toBe("an answer");
    const box = () => screen.getByRole("textbox", { name: "posts.message" }) as HTMLTextAreaElement;
    expect(box().value).toBe("half");
    fireEvent.change(box(), { target: { value: "half more" } });
    fireEvent.click(screen.getByRole("button", { name: "posts.closeDraft" }));
    await waitFor(() => expect(kept.get(null)?.text).toBe("half more"));
    fireEvent.click(screen.getByRole("button", { name: "posts.continueDraft" }));
    expect(box().value).toBe("half more");
    fireEvent.click(screen.getByRole("button", { name: "posts.publish" }));
    await waitFor(() => expect(kept.get(null)?.text).toBe(""));
    expect(onPost.mock.calls[0]!.slice(0, 2)).toEqual(["Plan B", "half more"]);
    fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    fireEvent.change(box(), { target: { value: "no" } });
    fireEvent.click(screen.getByRole("button", { name: "posts.discardDraft" }));
    fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    expect(box().value).toBe("");
  });

  it("keeps the files, colour and other channels of a post, and a file that arrives after the box is gone (T-966)", async () => {
    const plan = { id: "f1", name: "plan.docx" };
    const save = vi.fn();
    const drafts = { ready: true, save, of: (id: string | null) => id ? null : { subject: "News", text: "", html: "", files: [plan], color: "green" } };
    const onPost = vi.fn().mockResolvedValue(undefined);
    let arrive = (_id: string) => undefined as void;
    const onUpload = vi.fn(() => new Promise<string>((resolve) => { arrive = (id) => { resolve(id); }; }));
    const { container, unmount } = render(<ChannelPosts {...base} posts={posts} drafts={drafts} newestFirst onPost={onPost} onReply={vi.fn()} onUpload={onUpload} />);
    expect(screen.getByRole("button", { name: "posts.removeFile" })).toBeTruthy();
    expect((screen.getByRole("radio", { name: "posts.color.green" }) as HTMLInputElement).checked).toBe(true);
    const form = screen.getByRole("form", { name: "posts.new" });
    fireEvent.change(form.querySelector(".bc-post-attach input")!, { target: { files: [new File(["x"], "late.txt")] } });
    // Closing the page saves what is still waiting for a pause in the typing (BUG-245).
    fireEvent.change(screen.getByRole("textbox", { name: "posts.headline" }), { target: { value: "News!" } });
    window.dispatchEvent(new Event("pagehide"));
    expect(save).toHaveBeenLastCalledWith(null, { subject: "News!", text: "", html: "", files: [plan], color: "green" });
    unmount();
    expect(container.childElementCount).toBe(0);
    arrive("f2");
    await waitFor(() => expect(save).toHaveBeenLastCalledWith(null,
      { subject: "News!", text: "", html: "", files: [plan, { id: "f2", name: "late.txt" }], color: "green" }));
  });

  it("forgets the files of a reply only once it is in (T-966)", async () => {
    const save = vi.fn();
    let accept = () => undefined as void;
    const onReply = vi.fn(() => new Promise<void>((resolve) => { accept = () => resolve(); }));
    render(<ChannelPosts {...base} posts={posts} newestFirst onPost={vi.fn()} onReply={onReply} onUpload={vi.fn()}
      drafts={{ ready: true, save, of: (id) => id === "p2" ? { subject: "", text: "see", html: "see", files: [{ id: "f1", name: "a.txt" }] } : null }} />);
    fireEvent.keyDown(screen.getByRole("textbox", { name: "posts.replyLabel" }), { key: "Enter" });
    await waitFor(() => expect(onReply).toHaveBeenCalledWith("p2", "see", "see", false, ["f1"]));
    await new Promise((resolve) => setTimeout(resolve, 900));
    expect(save).not.toHaveBeenCalled();
    accept();
    await waitFor(() => expect(save).toHaveBeenLastCalledWith("p2", { subject: "", text: "", html: "" }), { timeout: 3000 });
  });

  it("keeps a reply that fails after its box is gone (T-943)", async () => {
    const save = vi.fn();
    let refuse = () => undefined as void;
    const onReply = vi.fn(() => new Promise<void>((_, reject) => { refuse = () => reject(new Error("offline")); }));
    const { unmount } = render(<ChannelPosts {...base} posts={posts} drafts={{ ready: true, of: () => null, save }} newestFirst onPost={vi.fn()} onReply={onReply} />);
    fireEvent.click(screen.getAllByRole("button", { name: "posts.reply" })[0]!);
    const box = screen.getByRole("textbox", { name: "posts.replyLabel" });
    fireEvent.change(box, { target: { value: "on my way" } });
    fireEvent.keyDown(box, { key: "Enter" });
    await waitFor(() => expect(onReply).toHaveBeenCalled());
    unmount();
    expect(save).not.toHaveBeenCalled();
    refuse();
    await waitFor(() => expect(save).toHaveBeenCalledWith("p1", { subject: "", text: "on my way", html: "on my way" }));
  });

  it("attaches a file to a reply and sends it with no text (T-442)", async () => {
    const onReply = vi.fn().mockResolvedValue(undefined);
    const onUpload = vi.fn().mockResolvedValue("f7");
    render(<ChannelPosts {...base} posts={posts} newestFirst onPost={vi.fn()} onReply={onReply} onUpload={onUpload} />);
    const first = screen.getByRole("article", { name: "Plan" });
    fireEvent.click(within(first).getByRole("button", { name: "posts.reply" }));
    const send = within(first).getByRole("button", { name: "posts.sendReply" });
    expect((send as HTMLButtonElement).disabled).toBe(true);
    fireEvent.change(first.querySelector<HTMLInputElement>(".bc-post-reply .bc-post-attach input")!, { target: { files: [new File(["x"], "notes.pdf")] } });
    await waitFor(() => expect((send as HTMLButtonElement).disabled).toBe(false));
    fireEvent.click(send);
    await waitFor(() => expect(onReply).toHaveBeenCalledWith("p1", "", "", false, ["f7"]));
  });

  it("takes files dropped on a reply box or a new post (T-443)", async () => {
    const onUpload = vi.fn().mockResolvedValue("f8");
    render(<ChannelPosts {...base} posts={posts} newestFirst onPost={vi.fn()} onReply={vi.fn()} onUpload={onUpload} />);
    const first = screen.getByRole("article", { name: "Plan" });
    fireEvent.click(within(first).getByRole("button", { name: "posts.reply" }));
    const file = new File(["x"], "shot.png", { type: "image/png" });
    const box = first.querySelector("form.bc-post-reply")!;
    fireEvent.dragEnter(box, { dataTransfer: { files: [file], types: ["Files"] } }); // T-444: it shows it takes the files
    expect(box.classList.contains("bc-file-over")).toBe(true);
    fireEvent.dragLeave(box, { dataTransfer: { files: [file], types: ["Files"] } });
    expect(box.classList.contains("bc-file-over")).toBe(false);
    fireEvent.dragEnter(box, { dataTransfer: { types: ["text/plain"] } }); // a text drag does not
    expect(box.classList.contains("bc-file-over")).toBe(false);
    fireEvent.drop(first.querySelector("form.bc-post-reply")!, { dataTransfer: { files: [file], types: ["Files"] } });
    await waitFor(() => expect(within(first).getByText("shot.png")).toBeTruthy());
    fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    fireEvent.drop(document.querySelector("form.bc-post-new")!, { dataTransfer: { files: [new File(["y"], "plan.docx")], types: ["Files"] } });
    await waitFor(() => expect(onUpload).toHaveBeenCalledTimes(2));
  });

  it("shows the formatting toolbar in a reply with its button, Ctrl+Shift+X and Alt+F10 (T-446)", async () => {
    render(<ChannelPosts {...base} posts={posts} newestFirst onPost={vi.fn()} onReply={vi.fn()} />);
    const first = screen.getByRole("article", { name: "Plan" });
    fireEvent.click(within(first).getByRole("button", { name: "posts.reply" }));
    const form = first.querySelector<HTMLFormElement>("form.bc-post-reply")!;
    const toggle = within(form).getByRole("button", { name: "composer.format.toggle" });
    expect(toggle.getAttribute("aria-pressed")).toBe("false");
    fireEvent.click(toggle);
    expect(toggle.getAttribute("aria-pressed")).toBe("true");
    fireEvent.keyDown(form, { code: "KeyX", key: "X", ctrlKey: true, shiftKey: true });
    expect(toggle.getAttribute("aria-pressed")).toBe("false");
    fireEvent.keyDown(form, { key: "F10", code: "F10", altKey: true });
    expect(toggle.getAttribute("aria-pressed")).toBe("true");
  });

  it("puts an emoji from the list into a reply (T-447)", async () => {
    render(<ChannelPosts {...base} posts={posts} newestFirst onPost={vi.fn()} onReply={vi.fn()} />);
    const first = screen.getByRole("article", { name: "Plan" });
    fireEvent.click(within(first).getByRole("button", { name: "posts.reply" }));
    const button = within(first).getByRole("button", { name: "composer.chooseEmoji" });
    fireEvent.click(button);
    expect(button.getAttribute("aria-expanded")).toBe("true");
    const picker = await within(first).findByRole("dialog", { name: "composer.chooseEmoji" });
    await waitFor(() => expect(picker.querySelector(".bc-emoji-grid button")).not.toBeNull());
    fireEvent.click(picker.querySelector(".bc-emoji-grid button")!);
    expect(within(first).queryByRole("dialog", { name: "composer.chooseEmoji" })).toBeNull();
  });

  it("opens a post's image in the viewer and walks on to a reply's image (T-317)", async () => {
    fileObjectUrl.mockImplementation((id: string) => Promise.resolve(`blob:${id}`));
    window.URL.revokeObjectURL = vi.fn();
    const picture = (fileId: string) => ({ fileId, name: `${fileId}.png`, size: 1, contentType: "image/png", inline: true });
    const withImages: ChannelPostView[] = [{ postId: "p9", subject: null, post: message("m9", "ann", "look", { attachments: [picture("a")] }), replyCount: 1,
      replies: [message("r9", "ben", "and this", { attachments: [picture("b")] })] }];
    render(<ChannelPosts {...base} posts={withImages} newestFirst onPost={vi.fn()} onReply={vi.fn()} />);
    fireEvent.click((await screen.findAllByRole("button", { name: "files.viewImage" }))[0]!);
    const viewer = await screen.findByRole("dialog");
    await waitFor(() => expect(viewer.querySelector("img")?.getAttribute("src")).toBe("blob:a"));
    fireEvent.click(screen.getByRole("button", { name: "files.viewerNext" }));
    await waitFor(() => expect(viewer.querySelector("img")?.getAttribute("src")).toBe("blob:b"));
    expect(viewer.textContent).toContain("BEN");
  });

  it("single keys on a focused post: S saves, Delete deletes one's own, E edits it (T-327)", () => {
    const single: ChannelPostView[] = [{ postId: "p1", subject: null, post: message("m1", "ann", "Mine"), replyCount: 0, replies: [] }];
    const onSave = vi.fn().mockResolvedValue(undefined);
    const onDelete = vi.fn().mockResolvedValue(undefined);
    const { container } = render(<ChannelPosts {...base} posts={single} newestFirst currentUserId="ann" onSave={onSave} onDelete={onDelete} onEdit={vi.fn()}
      onPost={vi.fn()} onReply={vi.fn()} />);
    const post = container.querySelector<HTMLElement>(".bc-post-message")!;
    fireEvent.keyDown(post, { key: "s" });
    expect(onSave).toHaveBeenCalledWith("p1", "m1");
    fireEvent.keyDown(post, { key: "Delete" });
    expect(onDelete).toHaveBeenCalledWith("p1", "m1", true);
    fireEvent.keyDown(post, { key: "e" });
    expect(screen.getByRole("button", { name: "posts.saveEdit" })).toBeTruthy();
  });

  it("R on a focused reply opens its thread's reply box; the person's own keys count (T-327, T-536)", () => {
    const single: ChannelPostView[] = [{ postId: "p1", subject: null, post: message("m1", "ben", "Post"), replyCount: 1, replies: [message("r1", "ben", "A reply")] }];
    const onSave = vi.fn().mockResolvedValue(undefined);
    const before = useSession.getState().settings;
    useSession.setState({ settings: { ...before, messageShortcuts: { save: "k" } } });
    try {
      const { container } = render(<ChannelPosts {...base} posts={single} newestFirst currentUserId="ann" onSave={onSave} onPost={vi.fn()} onReply={vi.fn()} />);
      const reply = container.querySelectorAll<HTMLElement>(".bc-post-message")[1]!;
      expect(container.querySelector("form.bc-post-reply")).toBeNull();
      fireEvent.keyDown(reply, { key: "r" });
      expect(container.querySelector("form.bc-post-reply")).not.toBeNull();
      fireEvent.keyDown(reply, { key: "s" });
      expect(onSave).not.toHaveBeenCalled();
      fireEvent.keyDown(reply, { key: "k" });
      expect(onSave).toHaveBeenCalledWith("p1", "r1");
    } finally {
      useSession.setState({ settings: before });
    }
  });

  it("puts a trust badge by a guest's name (T-329)", () => {
    const single: ChannelPostView[] = [{ postId: "p1", subject: null, post: message("m1", "gus", "Hello"), replyCount: 0, replies: [] }];
    render(<ChannelPosts {...base} posts={single} newestFirst onPost={vi.fn()} onReply={vi.fn()} trustOf={(id) => id === "gus" ? "guest" : undefined} />);
    expect(screen.getByText("trust.guest")).toBeTruthy();
  });

  it("offers to report someone else's post, not one's own (T-324)", () => {
    const single: ChannelPostView[] = [{ postId: "p1", subject: null, post: message("m1", "ben", "Buy now"), replyCount: 1, replies: [message("r1", "ann", "mine")] }];
    render(<ChannelPosts {...base} posts={single} newestFirst currentUserId="ann" onSave={vi.fn()} onPost={vi.fn()} onReply={vi.fn()} />);
    expect(screen.getAllByRole("button", { name: "report.open" })).toHaveLength(1);
  });

  it("attaches a file already in BlueChat to a post and a thread as a copy in the channel (T-338)", async () => {
    const onPost = vi.fn().mockResolvedValue(undefined);
    const hit = { fileId: "src1", name: "price.xlsx", size: 3, messageId: "m", conversationId: "c", sequence: 1, teamId: null, channelId: null, sentAt: "2026-12-01T00:00:00Z", place: null };
    const cloudFiles = { load: vi.fn().mockResolvedValue([hit]), copy: vi.fn().mockResolvedValue("copy1") };
    const { unmount } = render(<ChannelPosts {...base} posts={[]} newestFirst onPost={onPost} onReply={vi.fn()} onUpload={vi.fn()} cloudFiles={cloudFiles} />);
    fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    fireEvent.click(screen.getByRole("button", { name: "composer.cloudFiles" }));
    fireEvent.click(await screen.findByRole("checkbox", { name: "price.xlsx" }));
    fireEvent.click(screen.getByRole("button", { name: /composer.cloudAttach/ }));
    expect(await screen.findByText("price.xlsx")).toBeTruthy();
    expect(cloudFiles.copy).toHaveBeenCalledWith("src1");
    fireEvent.click(screen.getByRole("button", { name: "posts.publish" }));
    await waitFor(() => expect(onPost).toHaveBeenCalledWith(null, "", null, [], ["copy1"], ""));
    unmount();

    render(<ChannelPosts {...base} layout="threads" posts={[]} newestFirst onPost={onPost} onReply={vi.fn()} onUpload={vi.fn()} cloudFiles={cloudFiles} />);
    fireEvent.click(screen.getByRole("button", { name: "composer.cloudFiles" }));
    fireEvent.click(await screen.findByRole("checkbox", { name: "price.xlsx" }));
    fireEvent.click(screen.getByRole("button", { name: /composer.cloudAttach/ }));
    expect(await screen.findByText("price.xlsx")).toBeTruthy();
  });

  it("attaches uploaded files to a new post, which may then have no text", async () => {
    const onPost = vi.fn().mockResolvedValue(undefined);
    const onUpload = vi.fn().mockResolvedValue("f1");
    render(<ChannelPosts {...base} posts={[]} newestFirst onPost={onPost} onReply={vi.fn()} onUpload={onUpload} />);
    fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    const input = document.querySelector<HTMLInputElement>(".bc-post-attach input")!;
    fireEvent.change(input, { target: { files: [new File(["x"], "plan.txt", { type: "text/plain" })] } });
    expect(await screen.findByText("plan.txt")).toBeTruthy();
    expect(onUpload).toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "posts.publish" }));
    await waitFor(() => expect(onPost).toHaveBeenCalledWith(null, "", null, [], ["f1"], ""));
  });

  it("opens the author's profile card from a post's byline (T-344)", async () => {
    const actions = { load: vi.fn().mockResolvedValue({ userId: "ann", displayName: "Ann Le", email: "ann@acme.test", isGuest: false, department: null, jobTitle: null, managers: [], directReports: [] }), chat: vi.fn(), call: vi.fn() };
    render(<PersonCardProvider actions={actions}><ChannelPosts {...base} posts={posts} newestFirst onPost={vi.fn()} onReply={vi.fn()} onShowAllReplies={vi.fn()} /></PersonCardProvider>);
    fireEvent.click(screen.getAllByRole("button", { name: /person.open/ })[0]!);
    expect(await screen.findByRole("dialog", { name: /person.card/ })).toBeTruthy();
    expect(actions.load).toHaveBeenCalled();
  });

  it("shows meetings on now above a threads channel to open or join (T-343)", () => {
    const onJoinMeeting = vi.fn();
    const onShowAllReplies = vi.fn();
    const meeting: ChannelPostView = { postId: "pm", subject: null, post: message("mm", "ann", "Stand-up"), replyCount: 0, replies: [], meetingId: "meet-1", meetingLive: true };
    const over: ChannelPostView = { ...meeting, postId: "po", post: message("mo", "ann", "Yesterday"), meetingId: "meet-0", meetingLive: false };
    render(<ChannelPosts {...base} layout="threads" posts={[meeting, over]} newestFirst onPost={vi.fn()} onReply={vi.fn()} onShowAllReplies={onShowAllReplies}
      onJoinMeeting={onJoinMeeting} />);
    const strip = screen.getByRole("list", { name: "posts.liveMeetings" });
    expect(strip.querySelectorAll("li")).toHaveLength(1);
    fireEvent.click(within(strip).getByRole("button", { name: "meeting.join" }));
    expect(onJoinMeeting).toHaveBeenCalledWith("pm");
    fireEvent.click(within(strip).getByRole("button", { name: "posts.openThread" }));
    expect(onShowAllReplies).toHaveBeenCalledWith("pm");
    expect(screen.getByRole("complementary", { name: "posts.thread" })).toBeTruthy();
    expect(screen.getByText("posts.meetingOver")).toBeTruthy();
  });

  it.each(["posts", "threads"] as const)("starts a meeting from a post's replies, not while one is on (T-1030, %s)", (layout) => {
    const onMeetInPost = vi.fn();
    const quiet: ChannelPostView = { postId: "pq", subject: null, post: message("mq", "ann", "A question"), replyCount: 0, replies: [] };
    const open = (post: ChannelPostView) => {
      cleanup();
      render(<ChannelPosts {...base} layout={layout} linked={layout === "threads" ? { postId: "pq", reply: null } : null} posts={[post]} newestFirst onPost={vi.fn()} onReply={vi.fn()}
        onShowAllReplies={vi.fn()} onMeetInPost={onMeetInPost} />);
      if (!document.querySelector(".bc-post-reply")) fireEvent.click(screen.getAllByRole("button", { name: /posts\.(reply|replyInThread|openThread)$/ })[0]!);
    };
    open(quiet);
    fireEvent.click(screen.getByRole("button", { name: "posts.meetNow" }));
    expect(onMeetInPost).toHaveBeenCalledExactlyOnceWith("pq");
    open({ ...quiet, meetingId: "m", meetingLive: true });
    expect(document.querySelector(".bc-post-reply")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "posts.meetNow" })).toBeNull();
  });

  it("shows the threads layout oldest first, sends without a subject and opens a thread beside", async () => {
    const onPost = vi.fn().mockResolvedValue(undefined);
    const onShowAllReplies = vi.fn();
    render(<ChannelPosts {...base} layout="threads" posts={posts} newestFirst onPost={onPost} onReply={vi.fn()} onShowAllReplies={onShowAllReplies} />);
    expect(screen.getAllByRole("article").map((item) => item.textContent?.includes("Older post"))).toEqual([true, false]);
    expect(screen.queryByRole("textbox", { name: "posts.subject" })).toBeNull();
    fireEvent.change(screen.getByRole("textbox", { name: "posts.message" }), { target: { value: "Quick one" } });
    fireEvent.click(screen.getByRole("button", { name: "posts.send" }));
    await waitFor(() => expect(onPost).toHaveBeenCalledWith(null, "Quick one", null, [], [], "Quick one"));
    fireEvent.click(screen.getByRole("button", { name: "posts.threadReplies:3" }));
    expect(onShowAllReplies).toHaveBeenCalledWith("p1");
    expect(screen.getByRole("complementary", { name: "posts.thread" }).textContent).toContain("Second reply");
  });

  it("replies to the thread only or to the thread and the channel, and leads from the channel copy back to the thread (T-078)", async () => {
    const onReply = vi.fn().mockResolvedValue(undefined);
    const onShowAllReplies = vi.fn();
    const copy: ChannelPostView = { ...posts[1]!, postId: "p9", replyCount: 0, replies: [], repliedInPostId: "p1" };
    render(<ChannelPosts {...base} layout="threads" posts={[copy, ...posts]} newestFirst onPost={vi.fn()} onReply={onReply} onShowAllReplies={onShowAllReplies} />);
    fireEvent.click(screen.getByRole("button", { name: "posts.repliedInThread" }));
    expect(onShowAllReplies).toHaveBeenCalledWith("p1");
    const panel = screen.getByRole("complementary", { name: "posts.thread" });
    fireEvent.change(within(panel).getByRole("combobox", { name: "posts.replyWhere" }), { target: { value: "both" } });
    fireEvent.change(within(panel).getByRole("textbox", { name: "posts.replyLabel" }), { target: { value: "On it" } });
    fireEvent.click(within(panel).getByRole("button", { name: "posts.sendReply" }));
    await waitFor(() => expect(onReply).toHaveBeenCalledWith("p1", "On it", "On it", true));
  });

  it("follows a thread from its side panel (T-082)", () => {
    const onFollow = vi.fn().mockResolvedValue(undefined);
    render(<ChannelPosts {...base} layout="threads" posts={posts} newestFirst onPost={vi.fn()} onReply={vi.fn()} onShowAllReplies={vi.fn()} onFollow={onFollow} />);
    fireEvent.click(screen.getByRole("button", { name: "posts.threadReplies:3" }));
    const panel = screen.getByRole("complementary", { name: "posts.thread" });
    fireEvent.click(within(panel).getByRole("button", { name: "posts.follow" }));
    expect(onFollow).toHaveBeenCalledWith("p1", true);
  });

  it("hides replying when moderation closes replies while posting stays", () => {
    render(<ChannelPosts {...base} posts={posts} newestFirst canReply={false} onPost={vi.fn()} onReply={vi.fn()} />);
    expect(screen.getByRole("button", { name: "posts.start" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "posts.reply" })).toBeNull();
  });

  it("keeps the text and shows the failure when posting is refused, and hides writing for readers", async () => {
    const onPost = vi.fn().mockRejectedValue(new Error("no"));
    const { rerender } = render(<ChannelPosts {...base} posts={[]} newestFirst onPost={onPost} onReply={vi.fn()} />);
    expect(screen.getByRole("heading", { name: "posts.emptyTitle" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    fireEvent.change(screen.getByRole("textbox", { name: "posts.message" }), { target: { value: "Kept" } });
    fireEvent.click(screen.getByRole("button", { name: "posts.publish" }));
    expect(await screen.findByRole("alert")).toBeTruthy();
    expect((screen.getByRole("textbox", { name: "posts.message" }) as HTMLTextAreaElement).value).toBe("Kept");
    rerender(<ChannelPosts {...base} canPost={false} posts={posts} newestFirst onPost={onPost} onReply={vi.fn()} />);
    expect(screen.queryByRole("button", { name: "posts.start" })).toBeNull();
    expect(screen.queryByRole("button", { name: "posts.reply" })).toBeNull();
  });

  it("shows a channel meeting's post with Join while its room is open", () => {
    const onJoinMeeting = vi.fn();
    const meeting: ChannelPostView[] = [
      { postId: "p9", subject: null, post: message("m9", "ann", "Daily sync"), replyCount: 0, replies: [], meetingId: "mt1", meetingLive: true },
      { postId: "p8", subject: null, post: message("m8", "ann", "Yesterday"), replyCount: 0, replies: [], meetingId: "mt0", meetingLive: false },
    ];
    render(<ChannelPosts {...base} posts={meeting} newestFirst onPost={vi.fn()} onReply={vi.fn()} onJoinMeeting={onJoinMeeting} />);
    expect(screen.getByText("posts.meetingOn")).toBeTruthy();
    expect(screen.getByText("posts.meetingOver")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "meeting.join" }));
    expect(onJoinMeeting).toHaveBeenCalledWith("p9");
    expect(screen.getAllByRole("button", { name: "meeting.join" })).toHaveLength(1);
  });

  it("shows an org-wide team's automatic member change as a notice without replies (T-053)", () => {
    const notice = message("m7", "ann", "", { kind: 1, event: { type: "members.autoAdded", actorId: "ann", userIds: ["dan", "eve"], title: null } });
    render(<ChannelPosts {...base} posts={[{ postId: "p7", subject: null, post: notice, replyCount: 0, replies: [] }]} newestFirst onPost={vi.fn()} onReply={vi.fn()} />);
    expect(screen.getByText(/^chat\.system\.membersAutoAdded/)).toBeTruthy();
    expect(screen.queryByRole("button", { name: "posts.reply" })).toBeNull();
    expect(screen.queryByText("ANN")).toBeNull();
  });
});
