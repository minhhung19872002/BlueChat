import { describe, expect, it } from "vitest";
import { CallConnection, MAX_MARK_POINTS } from "./callConnection";

/** A connection without a peer: only the signalling socket, to see what marking sends (T-366). */
function bare() {
  const sent: Record<string, unknown>[] = [];
  const connection = Object.create(CallConnection.prototype) as CallConnection;
  Object.assign(connection, { ws: { readyState: WebSocket.OPEN, send: (text: string) => sent.push(JSON.parse(text) as Record<string, unknown>) } });
  return { connection, sent };
}

describe("marks on a shared screen", () => {
  it("sends the laser pointer, and [] to put it away (T-789)", () => {
    const { connection, sent } = bare();
    connection.point([10, 20], 3);
    connection.point(null);
    expect(sent).toEqual([{ v: 1, type: "pointer", points: [10, 20], color: 3 }, { v: 1, type: "pointer", points: [], color: 0 }]);
  });

  it("sends a short stroke whole and a long one in pieces that join up", () => {
    const { connection, sent } = bare();
    connection.mark("a", 2, [1, 2, 3, 4]);
    expect(sent).toEqual([{ v: 1, type: "mark", id: "a", color: 2, points: [1, 2, 3, 4] }]);

    sent.length = 0;
    const points = Array.from({ length: (MAX_MARK_POINTS + 100) * 2 }, (_, index) => index);
    connection.mark("b", 0, points);
    expect(sent.map((m) => m.id)).toEqual(["b", "b.1"]);
    const first = sent[0]!.points as number[], second = sent[1]!.points as number[];
    expect(first).toHaveLength(MAX_MARK_POINTS * 2);
    expect(second.slice(0, 2)).toEqual(first.slice(-2));
    expect(second.at(-1)).toBe(points.at(-1));
  });

  it("turns marking on and off and clears", () => {
    const { connection, sent } = bare();
    connection.annotate(true);
    connection.clearMarks();
    connection.annotate(false);
    expect(sent.map((m) => [m.type, m.on])).toEqual([["annotate", true], ["clearmarks", undefined], ["annotate", false]]);
  });
});
