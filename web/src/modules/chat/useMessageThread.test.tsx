import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, renderHook, waitFor } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { ChatMessage, MessagePage } from "../../api/types";
import { useMessageThread } from "./useMessageThread";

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
});
