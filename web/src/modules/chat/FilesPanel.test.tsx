import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { FilesPanel } from "./FilesPanel";
import { ChatWorkspace } from "./ChatWorkspace";

vi.mock("../../api/tus", () => ({ fileObjectUrl: vi.fn(() => new Promise(() => undefined)), conversationImageUrl: vi.fn(() => new Promise(() => undefined)) }));
vi.mock("../../api/client", () => ({ api: {}, ApiError: class ApiError extends Error {} }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(cleanup);

describe("files and photos tabs", () => {
  it("lists shared files with who sent them", () => {
    render(<FilesPanel photos={false} loading={false}
      files={[{ fileId: "f", name: "plan.pdf", size: 2048, contentType: "application/pdf", inline: true, author: "Ann", when: "today" }]} />);
    expect(screen.getByText("plan.pdf")).toBeTruthy();
    expect(screen.getByText("Ann · today")).toBeTruthy();
  });

  it("names an image among the files, not among the photos (BUG-354)", () => {
    const files = [{ fileId: "f", name: "stage.png", size: 2048, contentType: "image/png", inline: true, author: "Ann", when: "today" }];
    const { rerender } = render(<FilesPanel photos={false} loading={false} files={files} />);
    expect(screen.getByText("stage.png")).toBeTruthy();
    rerender(<FilesPanel photos loading={false} files={files} />);
    expect(screen.queryByText("stage.png")).toBeNull();
  });

  it("says when nothing was shared", () => {
    render(<FilesPanel photos loading={false} files={[]} />);
    expect(screen.getByText("files.nonePhotos")).toBeTruthy();
  });

  it("switches between the chat and its tabs, also with the arrow keys", () => {
    const onTabChange = vi.fn();
    const { rerender } = render(<ChatWorkspace conversations={[{ id: "c1", title: "Chat" }]} selectedId="c1" messages={[]} onSend={vi.fn()}
      tab="chat" onTabChange={onTabChange} tabContent={<p>file list</p>} />);
    expect(screen.getByRole("tab", { name: "chat.tab.chat" }).getAttribute("aria-selected")).toBe("true");
    expect(screen.queryByText("file list")).toBeNull();
    fireEvent.click(screen.getByRole("tab", { name: "chat.tab.files" }));
    expect(onTabChange).toHaveBeenCalledWith("files");
    fireEvent.keyDown(screen.getByRole("tab", { name: "chat.tab.chat" }), { key: "ArrowLeft" });
    expect(onTabChange).toHaveBeenLastCalledWith("links");

    rerender(<ChatWorkspace conversations={[{ id: "c1", title: "Chat" }]} selectedId="c1" messages={[]} onSend={vi.fn()}
      tab="photos" onTabChange={onTabChange} tabContent={<p>file list</p>} />);
    expect(screen.getByRole("tabpanel").textContent).toBe("file list");
    // Hidden, not removed: typing that is not saved yet is still there when the person comes back.
    expect(screen.queryByRole("textbox", { name: "composer.label" })).toBeNull();
    expect(document.querySelector(".bc-chat-tabbody")?.hasAttribute("hidden")).toBe(true);
  });
});

describe("links tab (T-345)", () => {
  it("lists shared links with who and when, opens them in a new tab and goes to their message", async () => {
    const { LinksPanel } = await import("./LinksPanel");
    const onShowMessage = vi.fn();
    render(<LinksPanel loading={false} onShowMessage={onShowMessage}
      links={[{ url: "https://docs.example.test/plan", messageId: "m1", author: "Ann", when: "09:00" }]} />);
    const link = screen.getByRole("link", { name: "docs.example.test" });
    expect(link.getAttribute("href")).toBe("https://docs.example.test/plan");
    expect(link.getAttribute("rel")).toContain("noopener");
    expect(screen.getByText("Ann · 09:00")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "links.showMessage" }));
    expect(onShowMessage).toHaveBeenCalledWith(expect.objectContaining({ messageId: "m1" }));
  });

  it("says when nothing was shared", async () => {
    const { LinksPanel } = await import("./LinksPanel");
    render(<LinksPanel loading={false} links={[]} />);
    expect(screen.getByText("links.none")).toBeTruthy();
  });
});
