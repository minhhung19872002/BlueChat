import { afterEach, describe, expect, it, vi } from "vitest";
import { makePreview } from "./filePreview";

const file = (type: string, size: number) => new File([new Uint8Array(size)], "x", { type });
const drawn = { fillRect: vi.fn(), drawImage: vi.fn() };
const close = vi.fn();
function browser(webp: boolean, bytes = 1000) {
  vi.stubGlobal("createImageBitmap", vi.fn(() => Promise.resolve({ width: 4000, height: 3000, close })));
  vi.spyOn(HTMLCanvasElement.prototype, "getContext").mockReturnValue(drawn as never);
  return vi.spyOn(HTMLCanvasElement.prototype, "toBlob").mockImplementation((done, type) => {
    done(new Blob([new Uint8Array(bytes)], { type: type === "image/webp" && !webp ? "image/png" : type }));
  });
}
afterEach(() => { vi.restoreAllMocks(); vi.unstubAllGlobals(); drawn.fillRect.mockClear(); drawn.drawImage.mockClear(); });

describe("the small picture of an upload (T-924)", () => {
  it("draws a large photo at most 960 pixels wide", async () => {
    browser(true);
    expect((await makePreview(file("image/jpeg", 3_000_000)))?.type).toBe("image/webp");
    expect(drawn.drawImage).toHaveBeenCalledWith(expect.anything(), 0, 0, 960, 720);
    expect(close).toHaveBeenCalled();
  });

  it("falls back to JPEG on white where the browser writes no WebP", async () => {
    browser(false);
    expect((await makePreview(file("image/png", 3_000_000)))?.type).toBe("image/jpeg");
    expect(drawn.fillRect).toHaveBeenCalled();
  });

  it("makes none for light images, moving images, other files, or when it would be too heavy", async () => {
    browser(true);
    for (const [type, size] of [["image/png", 1000], ["image/gif", 3_000_000], ["image/webp", 3_000_000], ["application/pdf", 3_000_000]] as const) expect(await makePreview(file(type, size))).toBeNull();
    browser(true, 300_000);
    expect(await makePreview(file("image/png", 3_000_000))).toBeNull();
  });
});
