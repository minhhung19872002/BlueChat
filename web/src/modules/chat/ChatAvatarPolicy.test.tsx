import { cleanup, render, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

const { conversationImageUrl } = vi.hoisted(() => ({ conversationImageUrl: vi.fn() }));
vi.mock("../../api/tus", () => ({ conversationImageUrl }));
const session = vi.hoisted(() => ({ me: {} as { groupChatImages?: boolean } }));
vi.mock("../../store/session", () => ({ useSession: (pick: (s: typeof session) => unknown) => pick(session) }));
afterEach(() => { cleanup(); conversationImageUrl.mockReset(); session.me = {}; });

const { ChatAvatar } = await import("./ChatAvatar");

describe("group chat images as the messaging policy allows (T-632)", () => {
  it("shows the chat's image, or only the generic mark when the policy turns images off", async () => {
    conversationImageUrl.mockResolvedValue("blob:image");
    const { container, unmount } = render(<ChatAvatar conversationId="c1" imageVersion="v1" />);
    await waitFor(() => expect(container.querySelector("img")).not.toBeNull());
    unmount();

    session.me = { groupChatImages: false };
    conversationImageUrl.mockClear();
    const plain = render(<ChatAvatar conversationId="c1" imageVersion="v1" />);
    expect(plain.container.querySelector("img")).toBeNull();
    expect(conversationImageUrl).not.toHaveBeenCalled();
  });
});
