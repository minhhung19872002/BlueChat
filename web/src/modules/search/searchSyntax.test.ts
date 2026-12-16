import { describe, expect, it } from "vitest";
import { parseSearchSyntax } from "./searchSyntax";

describe("search box modifiers (T-685)", () => {
  it("takes From:, In: and Sent: out of the words, quoted values too", () => {
    expect(parseSearchSyntax('budget From:Lan In:"Kho hàng" Sent:2026-12-01')).toEqual({ text: "budget", from: "Lan", in: "Kho hàng",
      sentFrom: "2026-12-01", sentTo: "2026-12-01" });
    expect(parseSearchSyntax('from:"Lan Anh" plan')).toEqual({ text: "plan", from: "Lan Anh" });
    expect(parseSearchSyntax("Sent:2026-12-05..2026-12-01")).toEqual({ text: "", sentFrom: "2026-12-01", sentTo: "2026-12-05" });
  });

  it("keeps the words of quotation marks, prefixes and Subject:, and leaves what it cannot read as words", () => {
    expect(parseSearchSyntax('"quarterly plan" budg*')).toEqual({ text: "quarterly plan budg" });
    // Subject: searches channel post subjects (T-709).
    expect(parseSearchSyntax('Subject:"launch plan" notes')).toEqual({ text: "notes", subject: "launch plan" });
    expect(parseSearchSyntax("Sent:yesterday")).toEqual({ text: "sent:yesterday" });
    expect(parseSearchSyntax("ratio 3:2 From:")).toEqual({ text: "ratio 3:2 From:" });
  });
});
