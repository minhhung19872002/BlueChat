import { cleanup, render, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

const load = vi.fn();
vi.mock("../../api/tus", () => ({ linkPreviewImageUrl: (...args: unknown[]) => load(...args) }));
const { PreviewImage } = await import("./PreviewImage");

describe("PreviewImage", () => {
  afterEach(() => { cleanup(); load.mockReset(); });

  it("shows BlueChat's copy of the image once it has loaded", async () => {
    load.mockResolvedValue("blob:preview");
    const { container } = render(<PreviewImage conversationId="c1" messageId="m1" />);
    await waitFor(() => expect(container.querySelector("img")?.getAttribute("src")).toBe("blob:preview"));
    expect(load).toHaveBeenCalledWith("c1", "m1");
    expect(container.querySelector("img")?.getAttribute("alt")).toBe("");
  });

  it("shows nothing when the image cannot be loaded", async () => {
    load.mockRejectedValue(new Error("404"));
    const { container } = render(<PreviewImage conversationId="c1" messageId="m1" />);
    await waitFor(() => expect(load).toHaveBeenCalled());
    expect(container.querySelector("img")).toBeNull();
  });
});
