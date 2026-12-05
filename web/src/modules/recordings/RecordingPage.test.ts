import { describe, expect, it } from "vitest";
import { streamTime } from "./RecordingPage";

describe("streamTime", () => {
  const stream = { offsetMs: 2000, durationMs: 5000 };

  it("is null before a stream starts and after it ends", () => {
    expect(streamTime(stream, 1999)).toBeNull();
    expect(streamTime(stream, 7001)).toBeNull();
  });

  it("is the time within the stream's own file, in seconds", () => {
    expect(streamTime(stream, 2000)).toBe(0);
    expect(streamTime(stream, 4500)).toBe(2.5);
    expect(streamTime(stream, 7000)).toBe(5);
  });
});
