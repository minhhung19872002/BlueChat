import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("../auth/auth", () => ({ sessionHeaders: () => ({ "X-BlueChat-Csrf": "1" }) }));
vi.mock("../config", () => ({ config: () => ({ apiUrl: "https://api.test" }) }));
const setFileAltText = vi.fn((_id: string, _alt: string) => Promise.resolve({}));
vi.mock("./client", () => ({
  api: { setFileAltText: (id: string, alt: string) => setFileAltText(id, alt) },
  ApiError: class ApiError extends Error {
    constructor(public readonly status: number, public readonly code: string, public readonly title: string) { super(code); }
  },
}));
afterEach(() => vi.unstubAllGlobals());

const { uploadFile, CHUNK_BYTES } = await import("./tus");
const { setAltText, altTextOf } = await import("./altText");

const headers = (values: Record<string, string>) => ({ get: (name: string) => values[name] ?? null });

describe("tus upload", () => {
  it("creates the upload, sends chunks and resumes from the server's offset after a dropped connection", async () => {
    const file = new File([new Uint8Array(CHUNK_BYTES + 100)], "big.bin");
    const calls: { method: string; offset?: string; size?: number }[] = [];
    let held = 0;
    let dropped = false;
    vi.stubGlobal("fetch", vi.fn(async (url: string, init: RequestInit) => {
      const h = init.headers as Record<string, string>;
      calls.push({ method: init.method!, offset: h["Upload-Offset"], size: (init.body as Blob | undefined)?.size });
      if (init.method === "POST") return { ok: true, status: 201, headers: headers({ Location: "/api/v1/files/f1", "Upload-Offset": "0" }) };
      if (init.method === "HEAD") return { ok: true, status: 200, headers: headers({ "Upload-Offset": String(held) }) };
      if (!dropped && held > 0) { dropped = true; held += 10; throw new TypeError("network down"); }
      held = Number(h["Upload-Offset"]) + (init.body as Blob).size;
      expect(url).toBe("https://api.test/api/v1/files/f1");
      return { ok: true, status: 204, headers: headers({ "Upload-Offset": String(held) }) };
    }));

    const progress = vi.fn();
    const id = await uploadFile("c1", file, progress, undefined, () => Promise.resolve());
    expect(id).toBe("f1");
    expect(calls.map((call) => call.method)).toEqual(["POST", "PATCH", "PATCH", "HEAD", "PATCH"]);
    expect(calls[1]).toMatchObject({ offset: "0", size: CHUNK_BYTES });
    expect(calls[4]).toMatchObject({ offset: String(CHUNK_BYTES + 10), size: 90 });
    expect(progress).toHaveBeenLastCalledWith({ sent: CHUNK_BYTES + 100, total: CHUNK_BYTES + 100 });
  });

  it("sends an image's alt text once it is uploaded (T-707)", async () => {
    const image = new File([new Uint8Array(4)], "chart.png", { type: "image/png" });
    setAltText(image, "  Sales by month  ");
    expect(altTextOf(image)).toBe("Sales by month");
    setAltText(image, "x".repeat(300));
    expect(altTextOf(image)).toHaveLength(240);
    setAltText(image, "Sales by month");
    vi.stubGlobal("fetch", vi.fn(async (_url: string, init: RequestInit) => init.method === "POST"
      ? { ok: true, status: 201, headers: headers({ Location: "/api/v1/files/f9", "Upload-Offset": "0" }) }
      : { ok: true, status: 204, headers: headers({ "Upload-Offset": "4" }) }));
    expect(await uploadFile("c1", image)).toBe("f9");
    expect(setFileAltText).toHaveBeenCalledWith("f9", "Sales by month");
    setFileAltText.mockClear();
    await uploadFile("c1", new File([new Uint8Array(4)], "plain.png", { type: "image/png" }));
    expect(setFileAltText).not.toHaveBeenCalled();
  });

  it("gives up at once when the server refuses the file", async () => {
    vi.stubGlobal("fetch", vi.fn(async () => ({ ok: false, status: 413, statusText: "Too large", headers: headers({}),
      json: async () => ({ code: "file_too_large", title: "Too large for chats" }) })));
    await expect(uploadFile("c1", new File(["x"], "x.bin"))).rejects.toMatchObject({ status: 413, code: "file_too_large" });
  });

  it("keeps retrying when the offset check itself fails while offline", async () => {
    const file = new File([new Uint8Array(10)], "small.bin");
    let patches = 0;
    let heads = 0;
    vi.stubGlobal("fetch", vi.fn(async (_url: string, init: RequestInit) => {
      if (init.method === "POST") return { ok: true, status: 201, headers: headers({ Location: "/api/v1/files/f2", "Upload-Offset": "0" }) };
      if (init.method === "HEAD") { heads++; if (heads === 1) throw new TypeError("still offline"); return { ok: true, status: 200, headers: headers({ "Upload-Offset": "0" }) }; }
      patches++;
      if (patches === 1) throw new TypeError("offline");
      return { ok: true, status: 204, headers: headers({ "Upload-Offset": "10" }) };
    }));
    await expect(uploadFile("c1", file, undefined, undefined, () => Promise.resolve())).resolves.toBe("f2");
    expect(heads).toBe(1);
  });
});
