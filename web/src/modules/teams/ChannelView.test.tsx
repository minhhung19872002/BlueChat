import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ChannelView } from "./ChannelView";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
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
});
