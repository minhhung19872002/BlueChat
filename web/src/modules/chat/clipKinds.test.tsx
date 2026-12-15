import { renderHook } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";

const session = vi.hoisted(() => ({ me: {} as { videoMessages?: boolean; audioMessages?: string } }));
vi.mock("../../store/session", () => ({ useSession: (pick: (s: typeof session) => unknown) => pick(session) }));
const { useClipKinds } = await import("./clipKinds");

describe("clip kinds from the messaging policy (T-633)", () => {
  it("allows both by default, audio only in chats with ChatsOnly, none when both are off", () => {
    expect(renderHook(() => useClipKinds("channel")).result.current).toEqual({ video: true, audio: true });
    session.me = { audioMessages: "ChatsOnly" };
    expect(renderHook(() => useClipKinds("chat")).result.current).toEqual({ video: true, audio: true });
    expect(renderHook(() => useClipKinds("channel")).result.current).toEqual({ video: true, audio: false });
    session.me = { videoMessages: false, audioMessages: "Disabled" };
    expect(renderHook(() => useClipKinds("chat")).result.current).toEqual({ video: false, audio: false });
  });
});
