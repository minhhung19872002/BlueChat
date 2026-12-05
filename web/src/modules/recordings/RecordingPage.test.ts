import { describe, expect, it } from "vitest";
import { sharingAt, speakerAt, streamTime } from "./RecordingPage";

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

describe("the call's events on the timeline", () => {
  const events = [
    { atMs: 0, type: "screens", participants: [] },
    { atMs: 0, type: "speaker", participant: "lan" },
    { atMs: 1250, type: "speaker", participant: "minh" },
    { atMs: 2500, type: "screens", participants: ["minh"] },
    { atMs: 4000, type: "screens", participants: [] },
  ];

  it("knows who was speaking at any time", () => {
    expect(speakerAt([], 100)).toBeNull();
    expect(speakerAt(events, 1000)).toBe("lan");
    expect(speakerAt(events, 1250)).toBe("minh");
  });

  it("knows who was sharing a screen, and says null for recordings without screen events", () => {
    expect(sharingAt(events, 2000)).toEqual([]);
    expect(sharingAt(events, 3000)).toEqual(["minh"]);
    expect(sharingAt(events, 5000)).toEqual([]);
    expect(sharingAt([{ atMs: 0, type: "speaker", participant: "lan" }], 10)).toBeNull();
  });
});
