import { notification } from "antd";
import { afterEach, describe, expect, it, vi } from "vitest";
import { applyBannerStyle } from "./bannerStyle";

afterEach(() => vi.restoreAllMocks());

describe("banner position and size (T-570)", () => {
  it("places banners in the chosen corner and makes them compact", () => {
    const config = vi.spyOn(notification, "config");
    applyBannerStyle("topLeft", "compact");
    expect(config).toHaveBeenLastCalledWith({ placement: "topLeft" });
    expect(document.body.classList.contains("bc-banners-compact")).toBe(true);
    applyBannerStyle(undefined, "comfy");
    expect(config).toHaveBeenLastCalledWith({ placement: "bottomRight" });
    expect(document.body.classList.contains("bc-banners-compact")).toBe(false);
  });
});
