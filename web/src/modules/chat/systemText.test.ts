import { describe, expect, it } from "vitest";
import i18n from "../../i18n";
import { systemText } from "./systemText";

describe("systemText", () => {
  it("tells the caller that no one answered, not that they missed their own call (BUG-188)", async () => {
    await i18n.changeLanguage("en");
    const event = (type: "call.missed" | "call.declined") => ({ type, actorId: "me", actorName: null, userIds: [], title: null }) as unknown as Parameters<typeof systemText>[0];
    expect(systemText(event("call.missed"), () => "Lan", i18n.t)).toBe("Missed call from Lan.");
    expect(systemText(event("call.missed"), () => "You", i18n.t, true)).toBe("No one answered your call.");
    expect(systemText(event("call.declined"), () => "You", i18n.t, true)).toBe("Your call was declined.");
  });

  it("names the admin and the settings they changed (T-919)", async () => {
    await i18n.changeLanguage("en");
    const event = { type: "team.settingsChanged" as const, actorId: "x", actorName: "Admin Ánh", userIds: [], title: "membersCanMentionTeam=on,guestsCanDeleteChannels=off,later=on" };
    expect(systemText(event, () => "Someone", i18n.t)).toBe(`Admin Ánh, an admin, changed the team's settings. ${i18n.t("teams.membersCanMentionTeam")}: on; ${i18n.t("teams.guestsCanDelete")}: off`);
  });
});
