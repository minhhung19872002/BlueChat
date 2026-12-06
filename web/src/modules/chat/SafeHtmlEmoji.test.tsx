import { cleanup, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

const { customEmojiImage } = vi.hoisted(() => ({ customEmojiImage: vi.fn() }));
vi.mock("../../api/customEmojis", () => ({ customEmojiImage }));
afterEach(cleanup);
const { SafeHtml, sanitizeMessageHtml } = await import("./SafeHtml");

const key = "custom:0b9e2c1a-8d1f-4c3a-9b8e-1f2a3b4c5d6e";

describe("organisation emojis in messages", () => {
  it("keep their marker only with a well-formed key, and show their image", async () => {
    expect(sanitizeMessageHtml(`<span data-type="emoji" data-id="${key}">:party:</span>`)).toContain(`data-id="${key}"`);
    expect(sanitizeMessageHtml(`<span data-type="emoji" data-id="custom:../../x">:party:</span>`)).not.toContain("data-id");
    customEmojiImage.mockResolvedValue("blob:party");
    render(<SafeHtml html={`<p>Done <span data-type="emoji" data-id="${key}">:party:</span></p>`} />);
    await waitFor(() => expect(screen.getByRole("img", { name: ":party:" }).getAttribute("src")).toBe("blob:party"));
    expect(customEmojiImage).toHaveBeenCalledWith(key);
  });
});
