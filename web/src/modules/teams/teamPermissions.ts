import type { TeamSettings } from "../../api/types";

/** What members and guests of a team may do, with the words for each: the admin's form and the notice of a change (T-898, T-919). */
export const TEAM_PERMISSIONS = [
  ["membersCanCreateUpdateChannels", "teams.membersCanCreate"], ["membersCanDeleteRestoreChannels", "teams.membersCanDelete"],
  ["membersCanCreatePrivateChannels", "teams.membersCanCreatePrivate"], ["membersCanManageTabs", "teams.membersCanManageTabs"],
  ["membersCanAddRemoveApps", "teams.membersCanAddRemoveApps"], ["membersCanEditMessages", "teams.membersCanEditMessages"],
  ["membersCanDeleteMessages", "teams.membersCanDeleteMessages"], ["membersCanMentionTeam", "teams.membersCanMentionTeam"],
  ["membersCanMentionChannel", "teams.membersCanMentionChannel"], ["membersCanManageTags", "teams.membersCanManageTags"],
  ["guestsCanCreateUpdateChannels", "teams.guestsCanCreate"], ["guestsCanDeleteChannels", "teams.guestsCanDelete"],
  ["guestsCanManageTags", "teams.guestsCanManageTags"],
] as const satisfies readonly (readonly [keyof TeamSettings, string])[];
