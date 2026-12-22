import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ChannelView } from "./ChannelView";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
vi.mock("../apps/AppTabFrame", () => ({ AppTabFrame: ({ name, app }: { name: string; app: { contentUrl: string } }) => <iframe title={name} src={app.contentUrl} /> }));
afterEach(cleanup);

describe("channel view", () => {
  it("switches between posts and files with clicks and arrow keys, loading files when first shown", () => {
    const onFilesShown = vi.fn();
    render(<ChannelView posts={<p>the posts</p>} files={<p>the files</p>} onFilesShown={onFilesShown} />);
    expect(screen.getByText("the posts")).toBeTruthy();
    fireEvent.click(screen.getByRole("tab", { name: "posts.tabFiles" }));
    expect(screen.getByText("the files")).toBeTruthy();
    expect(onFilesShown).toHaveBeenCalled();
    fireEvent.keyDown(screen.getByRole("tab", { name: "posts.tabFiles" }), { key: "ArrowLeft" });
    expect(screen.getByRole("tab", { name: "posts.tabPosts" }).getAttribute("aria-selected")).toBe("true");
    expect(screen.getByRole("tabpanel").textContent).toBe("the posts");
  });

  it("opens the tab a link names, once an app tab has loaded too, and copies a link to the open tab (T-591)", () => {
    const onFilesShown = vi.fn();
    const onCopyTabLink = vi.fn();
    const { unmount } = render(<ChannelView posts={<p>the posts</p>} files={<p>the files</p>} onFilesShown={onFilesShown} initialTab="files" onCopyTabLink={onCopyTabLink} />);
    expect(screen.getByRole("tabpanel").textContent).toBe("the files");
    expect(onFilesShown).toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "posts.copyTabLink" }));
    expect(onCopyTabLink).toHaveBeenCalledWith("files");
    fireEvent.contextMenu(screen.getByRole("tab", { name: "posts.tabFiles" }));
    expect(onCopyTabLink).toHaveBeenCalledTimes(2);
    unmount();
    const app = { id: "a1", name: "Board", url: "", app: { contentUrl: "https://apps.example/board" } as never };
    const { rerender } = render(<ChannelView posts={<p>the posts</p>} files={<p>f</p>} initialTab="app:a1" />);
    expect(screen.getByRole("tabpanel").textContent).toBe("the posts");
    rerender(<ChannelView posts={<p>the posts</p>} files={<p>f</p>} initialTab="app:a1" websiteTabs={[app]} />);
    expect(screen.getByRole("tab", { name: "Board" }).getAttribute("aria-selected")).toBe("true");
  });

  it("shows the Links tab, loading it when first shown, and goes back to the posts from a link (T-345)", () => {
    const onLinksShown = vi.fn();
    render(<ChannelView posts={<p>the posts</p>} files={<p>files</p>} onLinksShown={onLinksShown}
      links={(showPosts) => <button type="button" onClick={showPosts}>a link</button>} />);
    fireEvent.click(screen.getByRole("tab", { name: "chat.tab.links" }));
    expect(onLinksShown).toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "a link" }));
    expect(screen.getByRole("tab", { name: "posts.tabPosts" }).getAttribute("aria-selected")).toBe("true");
    expect(screen.getByRole("tabpanel").textContent).toBe("the posts");
  });

  it("starts a meeting now with the name given, or the channel's when left empty", () => {
    const onMeetNow = vi.fn();
    render(<ChannelView posts={<p>posts</p>} files={<p>files</p>} onMeetNow={onMeetNow} />);
    fireEvent.click(screen.getByRole("button", { name: "posts.meetNow" }));
    fireEvent.change(screen.getByLabelText("posts.meetingName"), { target: { value: "  Sprint review " } });
    fireEvent.click(screen.getByRole("button", { name: "posts.startMeeting" }));
    expect(onMeetNow).toHaveBeenCalledWith("Sprint review");
    fireEvent.click(screen.getByRole("button", { name: "posts.meetNow" }));
    fireEvent.click(screen.getByRole("button", { name: "posts.startMeeting" }));
    expect(onMeetNow).toHaveBeenLastCalledWith(null);
  });

  it("lists website tabs as links that open elsewhere, and adds and removes them", async () => {
    const onAddTab = vi.fn().mockResolvedValue(undefined);
    const onRemoveTab = vi.fn().mockResolvedValue(undefined);
    render(<ChannelView posts={<p>posts</p>} files={<p>files</p>} websiteTabs={[{ id: "w1", name: "Docs", url: "https://docs.example.com/" }]} onAddTab={onAddTab} onRemoveTab={onRemoveTab} />);
    const link = screen.getByRole("link", { name: "Docs" });
    expect(link.getAttribute("target")).toBe("_blank");
    expect(link.getAttribute("rel")).toBe("noopener noreferrer");
    fireEvent.click(screen.getByRole("button", { name: "posts.removeTab" }));
    expect(onRemoveTab).toHaveBeenCalledWith("w1");
    fireEvent.click(screen.getByRole("button", { name: "posts.addTab" }));
    fireEvent.change(screen.getByRole("textbox", { name: "posts.tabName" }), { target: { value: "Wiki" } });
    fireEvent.change(screen.getByLabelText("posts.tabUrl"), { target: { value: "https://wiki.example.com" } });
    fireEvent.click(screen.getByRole("button", { name: "posts.saveTab" }));
    await waitFor(() => expect(onAddTab).toHaveBeenCalledWith("Wiki", "https://wiki.example.com"));
  });

  it("renames a website tab (T-085)", async () => {
    const onRenameTab = vi.fn().mockResolvedValue(undefined);
    render(<ChannelView posts={<p>posts</p>} files={<p>files</p>} websiteTabs={[{ id: "w1", name: "Docs", url: "https://docs.example.com/" }]} onRenameTab={onRenameTab} />);
    fireEvent.click(screen.getByRole("button", { name: "posts.renameTab" }));
    const name = screen.getByRole("textbox", { name: "posts.tabName" });
    expect((name as HTMLInputElement).value).toBe("Docs");
    fireEvent.change(name, { target: { value: " Guide " } });
    // Renaming saves; it does not say "add tab" (BUG-137).
    expect(screen.queryByRole("button", { name: "posts.saveTab" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "chat.save" }));
    await waitFor(() => expect(onRenameTab).toHaveBeenCalledWith("w1", "Guide"));
    await waitFor(() => expect(screen.queryByRole("textbox", { name: "posts.tabName" })).toBeNull());
  });

  it("shows an app's tab among the channel's tabs and frames its page; adds an app tab without an address (D87)", async () => {
    const app = { id: "a1", name: "Tasks", contentUrl: "https://tasks.example.com/tab", validDomains: [] };
    const onAddTab = vi.fn().mockResolvedValue(undefined);
    render(<ChannelView posts={<p>the posts</p>} files={<p>the files</p>} websiteTabs={[{ id: "t1", name: "Our tasks", url: app.contentUrl, app },
      { id: "t2", name: "Wiki", url: "https://wiki.example.com" }]} apps={[app]} onAddTab={onAddTab} />);
    expect(screen.getByRole("link", { name: "Wiki" }).getAttribute("target")).toBe("_blank");
    fireEvent.click(screen.getByRole("tab", { name: "Our tasks" }));
    expect(screen.getByTitle("Our tasks").getAttribute("src")).toBe("https://tasks.example.com/tab");

    fireEvent.click(screen.getByRole("button", { name: "posts.addTab" }));
    fireEvent.change(screen.getByLabelText("posts.tabKind"), { target: { value: "a1" } });
    expect(screen.queryByLabelText("posts.tabUrl")).toBeNull();
    expect((screen.getByLabelText("posts.tabName") as HTMLInputElement).value).toBe("Tasks");
    fireEvent.click(screen.getByRole("button", { name: "posts.saveTab" }));
    await waitFor(() => expect(onAddTab).toHaveBeenCalledWith("Tasks", "", "a1"));
  });

  it("tells which tab is open, and goes to the posts when one is asked for (T-910)", () => {
    const onTab = vi.fn();
    const view = (asked: number) => <ChannelView posts={<p>the posts</p>} files={<p>the files</p>} initialTab="files" onTab={onTab} postsAsked={asked} />;
    const { rerender } = render(view(3));
    expect(screen.getByRole("tab", { selected: true }).textContent).toBe("posts.tabFiles");
    rerender(view(4));
    expect(screen.getByRole("tab", { selected: true }).textContent).toBe("posts.tabPosts");
    expect(onTab).toHaveBeenLastCalledWith("posts");
  });

  it("remembers the tab a channel was left on (T-910)", async () => {
    const { channelLeftOn, keepChannelTab } = await import("./channelLeftAs");
    keepChannelTab("c1", "files");
    keepChannelTab("c2", "notes");
    keepChannelTab("c2", "posts");
    expect([channelLeftOn("c1"), channelLeftOn("c2")]).toEqual(["files", undefined]);
    localStorage.setItem("bc.channelLeftAs", "broken");
    expect(channelLeftOn("c1")).toBeUndefined();
    localStorage.removeItem("bc.channelLeftAs");
  });
});
