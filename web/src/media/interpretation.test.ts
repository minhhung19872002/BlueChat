import { describe, expect, it } from "vitest";
import { choosableLanguages, interpretingNow, languageName, listenLanguages, voiceVolume } from "./interpretation";

const lan = "11111111-1111-1111-1111-111111111111";
const minh = "22222222-2222-2222-2222-222222222222";
const speaker = "33333333333333333333333333333333";
const interpreters = [{ userId: lan, from: "en", to: "vi" }, { userId: minh, from: "en", to: "fr" }];
const roomLan = lan.replace(/-/g, "");
const roomMinh = minh.replace(/-/g, "");

describe("language interpretation (T-597)", () => {
  it("offers each language the interpreters speak once", () => {
    expect(listenLanguages([...interpreters, { userId: speaker, from: "fr", to: "vi" }])).toEqual(["fr", "vi"]);
    expect(languageName("vi", "en")).toBe("Vietnamese");
  });

  it("with the original audio, silences the interpreters and plays everyone else", () => {
    expect(voiceVolume(roomLan, interpreters, "", 0.3, undefined)).toBe(0);
    expect(voiceVolume(speaker, interpreters, "", 0.3, undefined)).toBe(1);
  });

  it("with a language, plays its interpreter in full, the original at the balance and the other interpreters not at all", () => {
    expect(voiceVolume(roomLan, interpreters, "vi", 0.3, undefined)).toBe(1);
    expect(voiceVolume(roomMinh, interpreters, "vi", 0.3, undefined)).toBe(0);
    expect(voiceVolume(speaker, interpreters, "vi", 0.3, undefined)).toBe(0.3);
    expect(voiceVolume(speaker, interpreters, "vi", 7, undefined)).toBe(1);
  });

  it("lets an interpreter hear the original, and a meeting without interpreters plays everyone", () => {
    expect(voiceVolume(speaker, interpreters, "vi", 0.3, roomLan)).toBe(1);
    expect(voiceVolume(roomMinh, interpreters, "vi", 0.3, roomLan)).toBe(0);
    expect(voiceVolume(speaker, [], "vi", 0.3, undefined)).toBe(1);
    // A language no one interprets into any more falls back to the original.
    expect(voiceVolume(speaker, interpreters, "de", 0.3, undefined)).toBe(1);
  });
});

describe("switching direction (T-598)", () => {
  it("turns an interpreter around when they interpret into their first language, and offers both languages to listen in", () => {
    const now = interpretingNow(interpreters, [{ userId: lan, interpretingInto: "en" }, { userId: minh, interpretingInto: null }]);
    expect(now[0]).toEqual({ userId: lan, from: "vi", to: "en" });
    expect(now[1]).toEqual(interpreters[1]);
    expect(choosableLanguages(interpreters, now)).toEqual(["en", "fr", "vi"]);
    // Those listening in English now hear Lan; with no one into Vietnamese now, those listening in it hear the original in full.
    expect(voiceVolume(roomLan, now, "en", 0.3, undefined)).toBe(1);
    expect(voiceVolume(roomLan, now, "vi", 0.3, undefined)).toBe(0);
    expect(voiceVolume(speaker, now, "vi", 0.3, undefined)).toBe(1);
  });
});
