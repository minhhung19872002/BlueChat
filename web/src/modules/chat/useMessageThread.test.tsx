import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, renderHook, waitFor } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { ChatMessage, MessagePage } from "../../api/types";
import { MAX_PAGES, useMessageThread } from "./useMessageThread";

const { api } = vi.hoisted(() => ({ api: { messages: vi.fn(), changes: vi.fn() } }));
vi.mock("../../api/client", () => ({ api }));
afterEach(() => vi.clearAllMocks());

const message = (sequence: number, changeSequence = sequence, text = `m${sequence}`): ChatMessage => ({
  id: `id-${sequence}`, conversationId: "c", sequence, changeSequence, senderId: "u", clientMessageId: `x${sequence}`, kind: 0,
  bodyHtml: text, bodyText: text, importance: 0, event: null, reactions: [], sentAt: "2026-11-29T00:00:00Z", editedAt: null,
  isDeleted: false, replyTo: null, forwarded: null, mentions: [], attachments: [],
});
const page = (from: number, to: number, newest: number, hasMore: boolean, changeCursor = newest): MessagePage => ({
  messages: Array.from({ length: Math.max(0, to - from + 1) }, (_, index) => message(from + index)),
  hasMore, lastSequence: to, changeCursor, newestSequence: newest,
});

let client = new QueryClient();
beforeEach(() => { client = new QueryClient({ defaultOptions: { queries: { retry: false } } }); });

function wrapper({ children }: { children: ReactNode }) {
  return <QueryClientProvider client={client}>{children}</QueryClientProvider>;
}

describe("message thread", () => {
  it("opens at the newest page, loads older pages and merges edits and new messages", async () => {
    api.messages.mockImplementation((_id: string, param: { before?: number }) =>
      Promise.resolve(param.before === Number.MAX_SAFE_INTEGER ? page(51, 100, 100, true) : page(1, 50, 100, false)));
    const { result } = renderHook(() => useMessageThread("c", null), { wrapper });
    await waitFor(() => expect(result.current.messages).toHaveLength(50));
    expect(result.current.messages[0]!.sequence).toBe(51);
    expect(result.current.atNewest).toBe(true);
    expect(result.current.hasOlder).toBe(true);

    act(() => result.current.loadOlder());
    await waitFor(() => expect(result.current.messages).toHaveLength(100));
    expect(api.messages).toHaveBeenLastCalledWith("c", { before: 51, limit: 50 });
    expect(result.current.messages.map((item) => item.sequence)).toEqual(Array.from({ length: 100 }, (_, index) => index + 1));

    act(() => result.current.merge([message(60, 150, "edited"), message(60, 140, "older edit"), message(101, 151)]));
    // The newest version wins even when an older change arrives in the same batch.
    await waitFor(() => expect(result.current.messages.at(-1)!.sequence).toBe(101));
    expect(result.current.messages.find((item) => item.sequence === 60)!.bodyText).toBe("edited");
  });

  it("after jumping, new messages wait for 'newer' paging instead of leaving a gap", async () => {
    api.messages.mockImplementation((_id: string, param: { before?: number; after?: number }) =>
      Promise.resolve(param.before !== undefined ? page(10, 35, 100, true) : page(36, 85, 100, true)));
    const { result } = renderHook(() => useMessageThread("c", 10), { wrapper });
    await waitFor(() => expect(result.current.messages).toHaveLength(26));
    expect(api.messages).toHaveBeenCalledWith("c", { before: 36, limit: 50 });
    expect(result.current.atNewest).toBe(false);
    expect(result.current.hasNewer).toBe(true);

    act(() => result.current.merge([message(101)]));
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect(result.current.messages.at(-1)!.sequence).toBe(35);

    act(() => result.current.loadNewer());
    await waitFor(() => expect(result.current.messages.at(-1)!.sequence).toBe(85));
    expect(api.messages).toHaveBeenLastCalledWith("c", { after: 35, limit: 50 });
  });

  it("catches up through every page of changes after the last change number it holds", async () => {
    api.messages.mockResolvedValue(page(1, 3, 3, false, 7));
    api.changes.mockResolvedValueOnce({ messages: [message(4, 8)], hasMore: true, changeCursor: 8 })
      .mockResolvedValueOnce({ messages: [message(2, 9, "fixed")], hasMore: false, changeCursor: 9 });
    const { result } = renderHook(() => useMessageThread("c", null), { wrapper });
    await waitFor(() => expect(result.current.messages).toHaveLength(3));

    await act(() => result.current.catchUp());
    expect(api.changes.mock.calls).toEqual([["c", 7], ["c", 8]]);
    await waitFor(() => expect(result.current.messages.map((item) => item.bodyText)).toEqual(["m1", "fixed", "m3", "m4"]));
  });

  it("puts a message that arrives after a later one in its place instead of dropping it", async () => {
    api.messages.mockResolvedValue(page(1, 10, 10, false));
    const { result } = renderHook(() => useMessageThread("c", null), { wrapper });
    await waitFor(() => expect(result.current.messages).toHaveLength(10));
    act(() => result.current.merge([message(12)]));
    await waitFor(() => expect(result.current.messages.at(-1)!.sequence).toBe(12));
    act(() => result.current.merge([message(11)]));
    await waitFor(() => expect(result.current.messages.map((item) => item.sequence).slice(-3)).toEqual([10, 11, 12]));
  });

  it("goes round again when asked to catch up while a catch-up is running, and works for an empty chat", async () => {
    api.messages.mockResolvedValue(page(1, 0, 0, false, 0));
    let release!: () => void;
    api.changes.mockImplementationOnce(() => new Promise((resolve) => { release = () => resolve({ messages: [], hasMore: false, changeCursor: 0 }); }))
      .mockResolvedValueOnce({ messages: [message(1, 1)], hasMore: false, changeCursor: 1 });
    const { result } = renderHook(() => useMessageThread("c", null), { wrapper });
    await waitFor(() => expect(api.messages).toHaveBeenCalled());
    await waitFor(() => expect(result.current.loading).toBe(false));

    let first!: Promise<void>;
    act(() => { first = result.current.catchUp(); });
    act(() => { void result.current.catchUp(); });
    release();
    await act(() => first);
    expect(api.changes.mock.calls).toEqual([["c", 0], ["c", 0]]);
    await waitFor(() => expect(result.current.messages.map((item) => item.sequence)).toEqual([1]));
  });

  it("catches up when it comes back to a chat whose window is cached (BUG-099)", async () => {
    api.messages.mockImplementation((id: string) => Promise.resolve(page(1, 1, 1, false, id === "a" ? 10 : 20)));
    api.changes.mockResolvedValue({ messages: [], hasMore: false, changeCursor: 20 });
    const { result, rerender } = renderHook(({ id }) => useMessageThread(id, null), { wrapper, initialProps: { id: "a" } });
    await waitFor(() => expect(result.current.messages).toHaveLength(1));
    rerender({ id: "b" });
    await waitFor(() => expect(result.current.loading).toBe(false));
    expect(api.changes).not.toHaveBeenCalled();

    api.changes.mockResolvedValue({ messages: [message(2, 11, "while away")], hasMore: false, changeCursor: 11 });
    rerender({ id: "a" });
    await waitFor(() => expect(result.current.messages.map((item) => item.bodyText)).toEqual(["m1", "while away"]));
    expect(api.changes).toHaveBeenCalledWith("a", 10);
  });

  it("keeps each chat's change cursor to itself", async () => {
    api.messages.mockImplementation((id: string) => Promise.resolve(page(1, 1, 1, false, id === "a" ? 5000 : 30)));
    api.changes.mockResolvedValue({ messages: [], hasMore: false, changeCursor: 5000 });
    const { result, rerender } = renderHook(({ id }) => useMessageThread(id, null), { wrapper, initialProps: { id: "a" } });
    await waitFor(() => expect(result.current.messages).toHaveLength(1));
    const running = result.current.catchUp();
    rerender({ id: "b" });
    await act(() => running);
    await waitFor(() => expect(result.current.loading).toBe(false));
    api.changes.mockResolvedValue({ messages: [], hasMore: false, changeCursor: 30 });
    await act(() => result.current.catchUp());
    expect(api.changes).toHaveBeenLastCalledWith("b", 30);
  });

  it("keeps at most MAX_PAGES pages while scrolling far back, and can come forward again", async () => {
    const newest = 50 * (MAX_PAGES + 3);
    api.messages.mockImplementation((_id: string, param: { before?: number; after?: number }) => {
      if (param.after !== undefined) return Promise.resolve(page(param.after + 1, Math.min(param.after + 50, newest), newest, true));
      const before = Math.min(param.before!, newest + 1);
      return Promise.resolve(page(Math.max(1, before - 50), before - 1, newest, before - 50 > 1));
    });
    const { result } = renderHook(() => useMessageThread("c", null), { wrapper });
    await waitFor(() => expect(result.current.messages).toHaveLength(50));
    for (let i = 0; i < MAX_PAGES + 2; i++) {
      const oldest = result.current.messages[0]!.sequence;
      act(() => result.current.loadOlder());
      await waitFor(() => expect(result.current.messages[0]!.sequence).toBeLessThan(oldest));
    }
    expect(result.current.messages.length).toBeLessThanOrEqual(MAX_PAGES * 50);
    expect(result.current.atNewest).toBe(false);
    expect(result.current.hasNewer).toBe(true);
    const newestShown = result.current.messages.at(-1)!.sequence;
    act(() => result.current.loadNewer());
    await waitFor(() => expect(result.current.messages.at(-1)!.sequence).toBeGreaterThan(newestShown));
  });

  it("can still go back to older messages after scrolling far back and forward again", async () => {
    const newest = 50 * (MAX_PAGES * 2 + 2);
    api.messages.mockImplementation((_id: string, param: { before?: number; after?: number }) => {
      if (param.after !== undefined) {
        const to = Math.min(param.after + 50, newest);
        return Promise.resolve({ ...page(param.after + 1, to, newest, to < newest) });
      }
      const before = Math.min(param.before!, newest + 1);
      return Promise.resolve(page(Math.max(1, before - 50), before - 1, newest, before - 50 > 1));
    });
    const { result } = renderHook(() => useMessageThread("c", null), { wrapper });
    await waitFor(() => expect(result.current.messages).toHaveLength(50));
    for (let i = 0; i < MAX_PAGES * 2; i++) {
      const oldest = result.current.messages[0]!.sequence;
      act(() => result.current.loadOlder());
      await waitFor(() => expect(result.current.messages[0]!.sequence).toBeLessThan(oldest));
    }
    for (let i = 0; i < MAX_PAGES + 2 && result.current.hasNewer; i++) {
      const newestShown = result.current.messages.at(-1)!.sequence;
      act(() => result.current.loadNewer());
      await waitFor(() => expect(result.current.messages.at(-1)!.sequence).toBeGreaterThan(newestShown));
    }
    expect(result.current.hasOlder).toBe(true);
    const oldest = result.current.messages[0]!.sequence;
    act(() => result.current.loadOlder());
    await waitFor(() => expect(result.current.messages[0]!.sequence).toBeLessThan(oldest));
  });
});
