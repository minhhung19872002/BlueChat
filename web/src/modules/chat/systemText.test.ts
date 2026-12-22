import { describe, expect, it } from "vitest";
import i18n from "../../i18n";
import { systemText } from "./systemText";

describe("systemText", () => {
  it("names the admin and the settings they changed (T-919)", async () => {
    await i18n.changeLanguage("en");
    const event = { type: "team.settingsChanged" as const, actorId: "x", actorName: "Admin Ánh", userIds: [], title: "membersCanMentionTeam=on,guestsCanDeleteChannels=off,later=on" };
    expect(systemText(event, () => "Someone", i18n.t)).toBe(`Admin Ánh, an admin, changed the team's settings. ${i18n.t("teams.membersCanMentionTeam")}: on; ${i18n.t("teams.guestsCanDelete")}: off`);
  });
});
