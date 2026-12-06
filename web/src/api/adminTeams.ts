import { request } from "./client";
import type { TeamMember } from "./types";

export interface AdminTeam { id: string; name: string; visibility: number; members: number; owners: number; channels: number; archived: boolean; createdAt: string; deletedAt: string | null }

export const adminTeamsApi = {
  list: (q: string, ownerless: boolean, deleted: boolean) =>
    request<AdminTeam[]>("GET", `/api/v1/admin/teams?q=${encodeURIComponent(q)}&ownerless=${ownerless}&deleted=${deleted}`),
  members: (teamId: string) => request<TeamMember[]>("GET", `/api/v1/admin/teams/${teamId}/members`),
  setArchived: (teamId: string, archived: boolean) => request<boolean>("PUT", `/api/v1/admin/teams/${teamId}/archived`, { archived }),
  remove: (teamId: string) => request<boolean>("DELETE", `/api/v1/admin/teams/${teamId}`),
  restore: (teamId: string) => request<boolean>("POST", `/api/v1/admin/teams/${teamId}/restore`),
  setMember: (teamId: string, userId: string, role: number) => request<TeamMember[]>("PUT", `/api/v1/admin/teams/${teamId}/members/${userId}`, { role }),
  removeMember: (teamId: string, userId: string) => request<boolean>("DELETE", `/api/v1/admin/teams/${teamId}/members/${userId}`),
};
