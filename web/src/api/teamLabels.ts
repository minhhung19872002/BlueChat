import { request } from "./client";

/** Which teams the shared channels of a team with the label may be shared with (T-918), as the API numbers it. */
export const TeamLabelSharing = { Any: 0, InternalOnly: 1, SameLabelOnly: 2, PrivateTeamOnly: 3 } as const;

/** A sensitivity label for teams: privacy 0 public, 1 private, null when the owners choose. */
export interface TeamLabel { id: string; name: string; description: string | null; privacy: number | null; allowGuests: boolean; discoverable: boolean; sharing: number; /** Goes on new teams until their creator chooses another (T-923). */ default?: boolean; /** Messages of its teams' channels may be forwarded (T-980). */ allowForwarding?: boolean }

/** What a team update sends to take the label off, and a new team to go without the default one; leaving `labelId` out keeps it. */
export const NO_LABEL = "00000000-0000-0000-0000-000000000000";

export const teamLabelsApi = {
  list: () => request<TeamLabel[]>("GET", "/api/v1/team-labels"),
  create: (label: Omit<TeamLabel, "id">) => request<TeamLabel>("POST", "/api/v1/admin/team-labels", label),
  update: (id: string, label: Omit<TeamLabel, "id">) => request<TeamLabel>("PUT", `/api/v1/admin/team-labels/${id}`, label),
  remove: (id: string) => request<unknown>("DELETE", `/api/v1/admin/team-labels/${id}`),
};
