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

  it("tells the desktop app, whose notifications follow (T-903)", () => {
    const postMessage = vi.fn();
    (window as unknown as { chrome?: unknown }).chrome = { webview: { postMessage } };
    try {
      applyBannerStyle("topLeft", "compact");
      applyBannerStyle(undefined, undefined);
    } finally {
      delete (window as unknown as { chrome?: unknown }).chrome;
    }
    expect(postMessage.mock.calls.map(([json]) => JSON.parse(json as string) as unknown)).toEqual([
      { type: "banners", corner: "topLeft", on: true }, { type: "banners", corner: "bottomRight", on: false }]);
  });
});
