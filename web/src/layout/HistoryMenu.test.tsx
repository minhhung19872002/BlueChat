import { describe, expect, it } from "vitest";
import { HISTORY_SIZE, placeLabel, pushHistory } from "./HistoryMenu";

describe("history menu (T-416)", () => {
  it("keeps the newest place on top, once each, and at most twenty", () => {
    let list = pushHistory([], { path: "/chat?c=1", label: "Chat" });
    list = pushHistory(list, { path: "/calendar", label: "Calendar" });
    list = pushHistory(list, { path: "/chat?c=1", label: "Chat · Sprint" });
    expect(list).toEqual([{ path: "/chat?c=1", label: "Chat · Sprint" }, { path: "/calendar", label: "Calendar" }]);
    for (let i = 0; i < 30; i++) list = pushHistory(list, { path: `/teams/${i}`, label: "Teams" });
    expect(list).toHaveLength(HISTORY_SIZE);
    expect(list[0]!.path).toBe("/teams/29");
  });

  it("names a place by its app and the heading it showed", () => {
    const name = (key: string) => ({ chat: "Chat", calendar: "Calendar" })[key] ?? key;
    expect(placeLabel("/chat?c=1", name, " Sprint team ")).toBe("Chat · Sprint team");
    expect(placeLabel("/calendar", name, "Calendar")).toBe("Calendar");
    expect(placeLabel("/calendar", name, null)).toBe("Calendar");
    expect(placeLabel("/settings", name, null)).toBe("/settings");
  });
});
