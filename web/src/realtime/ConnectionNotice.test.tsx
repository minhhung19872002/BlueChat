import { QueryClient, QueryClientProvider, useQuery } from "@tanstack/react-query";
import { act, cleanup, render, screen } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
const { ConnectionNotice } = await import("./ConnectionNotice");

const say = (type: string) => act(() => { window.dispatchEvent(new Event(type)); });
const wait = (ms: number) => act(async () => { await vi.advanceTimersByTimeAsync(ms); });

describe("connection notice (T-937)", () => {
  beforeEach(() => { vi.useFakeTimers(); });
  afterEach(() => { cleanup(); vi.useRealTimers(); });

  it("speaks up only when the break lasts, and goes when connected again", async () => {
    render(<QueryClientProvider client={new QueryClient()}><ConnectionNotice /></QueryClientProvider>);
    say("bc:disconnected");
    await wait(1_000);
    say("bc:connected");
    await wait(10_000);
    expect(screen.queryByRole("status")).toBeNull();
    say("bc:disconnected");
    await wait(2_000);
    say("bc:disconnected"); // another try failed: the clock is not started again
    await wait(2_500);
    expect(screen.getByRole("status").textContent).toBe("app.reconnecting");
    say("bc:connected");
    expect(screen.queryByRole("status")).toBeNull();
  });

  it("reads again what is on screen after a break, but not threads and what never goes stale (BUG-179)", async () => {
    const reads = { chats: vi.fn(() => 1), activity: vi.fn(() => 1), thread: vi.fn(() => 1), picture: vi.fn(() => 1) };
    const Page = () => {
      useQuery({ queryKey: ["chats"], queryFn: reads.chats });
      useQuery({ queryKey: ["activity"], queryFn: reads.activity });
      useQuery({ queryKey: ["chat", "c", "messages", "latest"], queryFn: reads.thread });
      useQuery({ queryKey: ["picture"], queryFn: reads.picture, staleTime: Infinity });
      return null;
    };
    render(<QueryClientProvider client={new QueryClient()}><ConnectionNotice /><Page /></QueryClientProvider>);
    await wait(10);
    say("bc:connected");
    await wait(3_000);
    expect([reads.chats, reads.activity, reads.thread, reads.picture].map((read) => read.mock.calls.length)).toEqual([2, 1, 1, 1]);
    say("bc:disconnected");
    say("bc:connected");
    await wait(3_000);
    expect([reads.chats, reads.activity, reads.thread, reads.picture].map((read) => read.mock.calls.length)).toEqual([3, 2, 1, 1]);
  });
});
