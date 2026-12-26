import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import "../../i18n";
import { FollowedThreads } from "./FollowedThreads";

const { followedPosts, markFollowedPost, followPost, popOutChannelPost } = vi.hoisted(() => ({ followedPosts: vi.fn(), markFollowedPost: vi.fn(), followPost: vi.fn(), popOutChannelPost: vi.fn() }));
vi.mock("../../api/client", () => ({ api: { followedPosts, markFollowedPost, followPost } }));
vi.mock("../../api/activityBadge", () => ({ TEAMS_BADGE_REFRESH: "badge" }));
vi.mock("../../layout/popOut", () => ({ popOutChannelPost }));
vi.mock("../../realtime/gateway", () => ({ onEvent: (next: (event: unknown) => void) => { emit = next; return () => undefined; } }));

let emit: (event: unknown) => void = () => undefined;
const post = (id: number, unread = 0) => ({ teamId: "t", teamName: "Kho", channelId: "c", channelName: "Chung", postId: `p${id}`, subject: null, text: `Post ${id}`, authorId: "a", lastActivityAt: "2026-12-24T08:00:00Z", unread });
const show = (onOpen = vi.fn()) => { render(<QueryClientProvider client={new QueryClient()}><FollowedThreads onOpen={onOpen} /></QueryClientProvider>); return onOpen; };
afterEach(cleanup);

it("counts followed posts with new replies, lists the first of them and opens one (T-955)", async () => {
  followedPosts.mockResolvedValue(Array.from({ length: 10 }, (_, i) => post(i, i < 2 ? 3 : 0)));
  const onOpen = show();
  const heading = await screen.findByRole("button", { expanded: false });
  expect(screen.getByRole("img", { name: "2 followed posts with new replies" }).textContent).toBe("2");
  expect(screen.queryByRole("list")).toBeNull();
  fireEvent.click(heading);
  expect(screen.getAllByRole("listitem")).toHaveLength(8);
  fireEvent.click(screen.getByRole("button", { name: "Show 2 more" }));
  expect(screen.getAllByRole("listitem")).toHaveLength(10);
  fireEvent.click(screen.getByRole("checkbox", { name: "Unread only" }));
  expect(screen.getAllByRole("listitem")).toHaveLength(2);
  fireEvent.click(screen.getByRole("button", { name: /^Post 1/ }));
  expect(onOpen).toHaveBeenCalledWith(expect.objectContaining({ postId: "p1" }));
});

it("shows nothing without followed posts, and says so when none has new replies (T-955)", async () => {
  followedPosts.mockResolvedValue([post(1)]);
  show();
  fireEvent.click(await screen.findByRole("button", { expanded: false }));
  fireEvent.click(screen.getByRole("checkbox"));
  expect(screen.getByText("No new replies in the posts you follow.")).toBeTruthy();
  cleanup();
  followedPosts.mockResolvedValue([]);
  show();
  await vi.waitFor(() => expect(followedPosts).toHaveBeenCalled());
  expect(screen.queryByRole("button")).toBeNull();
});

it("marks one as read or unread, opens it in a window and unfollows it from the list (T-972)", async () => {
  followedPosts.mockResolvedValue([post(1, 2), { ...post(2), hasReplies: true }, post(3)]);
  markFollowedPost.mockResolvedValue({});
  followPost.mockRejectedValue(new Error("offline"));
  show();
  fireEvent.click(await screen.findByRole("button", { expanded: false, name: /posts/i }));
  const act = async (id: number, name: string) => {
    fireEvent.click(screen.getByRole("button", { name: `Options for Post ${id}` }));
    fireEvent.click(screen.getByRole("button", { name }));
  };
  await act(1, "Mark as read");
  await act(2, "Mark as unread");
  await vi.waitFor(() => expect(markFollowedPost.mock.calls).toEqual([["p1", true], ["p2", false]]));
  await act(3, "Open conversation in new window");
  expect(popOutChannelPost).toHaveBeenCalledWith("t", "c", "p3");
  fireEvent.click(screen.getByRole("button", { name: "Options for Post 3" }));
  expect(screen.queryByRole("button", { name: /^Mark as/ })).toBeNull();
  fireEvent.click(screen.getByRole("button", { name: "Unfollow thread" }));
  expect((await screen.findByRole("alert")).textContent).toBe("That did not work. Try again.");
  expect(followPost).toHaveBeenCalledWith("t", "c", "p3", false);
});

it("looks again when a channel whose new posts are followed has something new, not for any other (T-981)", async () => {
  followedPosts.mockReset().mockResolvedValue([post(1)]);
  show();
  await screen.findByRole("button", { expanded: false });
  followedPosts.mockResolvedValue([post(1, 2)]);
  emit({ type: "channel.activity", payload: { postId: "p1" } });
  await new Promise((done) => setTimeout(done, 20));
  expect(followedPosts).toHaveBeenCalledTimes(1);
  emit({ type: "channel.activity", payload: { postId: "p1", followed: true } });
  expect(await screen.findByRole("img", { name: "1 followed posts with new replies" })).toBeTruthy();
});
