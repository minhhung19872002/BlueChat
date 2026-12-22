import { request } from "./client";
import type { Team, TeamMember, TeamSettings, TeamTemplate } from "./types";

/** An organisation template as admins send it (T-051): visibility 0 public, 1 private; at most 15 channels. */
export interface TemplateBody { name: string; description: string | null; visibility: number; settings: TeamSettings | null; channels: { name: string; description: string | null }[] }

export interface AdminTeam { id: string; name: string; visibility: number; members: number; owners: number; channels: number; archived: boolean; createdAt: string; deletedAt: string | null;
  /** T-898: guests, private and shared channels, and when the expiration policy deletes the team. */
  guests?: number; privateChannels?: number; sharedChannels?: number; expiresAt?: string | null;
  /** The name of its sensitivity label (T-918). */
  label?: string | null; description?: string | null }

/** A channel as admins see it (T-230): type 0 standard, 1 private, 2 shared; deletedAt within 30 days can be restored. */
export interface AdminChannel { id: string; name: string; description: string | null; type: number; isGeneral: boolean; members: number; owners: number; deletedAt: string | null }

export interface AdminChannelMember { userId: string; displayName: string; email: string | null; role: number; external?: boolean }

/** Who manages tags (T-895), as the API numbers it. */
export const TagManagers = { OwnersAndMembers: 0, OwnersMembersAndGuests: 1, Owners: 2, Disabled: 3 } as const;
export interface TagManagement { managers: number; ownersCanChange: boolean }

export const adminTeamsApi = {
  createTemplate: (body: TemplateBody) => request<TeamTemplate>("POST", "/api/v1/admin/team-templates", body),
  updateTemplate: (id: string, body: TemplateBody) => request<TeamTemplate>("PUT", `/api/v1/admin/team-templates/${id}`, body),
  deleteTemplate: (id: string) => request<{ deleted: boolean }>("DELETE", `/api/v1/admin/team-templates/${id}`),
  templateFromTeam: (teamId: string, name: string) => request<TeamTemplate>("POST", `/api/v1/admin/team-templates/from-team/${teamId}`, { name, description: null }),
  channels: (teamId: string) => request<AdminChannel[]>("GET", `/api/v1/admin/teams/${teamId}/channels`),
  updateChannel: (teamId: string, channelId: string, name: string, description: string | null) =>
    request<AdminChannel>("PUT", `/api/v1/admin/teams/${teamId}/channels/${channelId}`, { name, description }),
  removeChannel: (teamId: string, channelId: string) => request<boolean>("DELETE", `/api/v1/admin/teams/${teamId}/channels/${channelId}`),
  restoreChannel: (teamId: string, channelId: string) => request<AdminChannel>("POST", `/api/v1/admin/teams/${teamId}/channels/${channelId}/restore`),
  list: (q: string, ownerless: boolean, deleted: boolean, expiresWithinDays: number | null = null) =>
    request<AdminTeam[]>("GET", `/api/v1/admin/teams?q=${encodeURIComponent(q)}&ownerless=${ownerless}&deleted=${deleted}${expiresWithinDays ? `&expiresWithinDays=${expiresWithinDays}` : ""}`),
  /** Adds a team for its owners (T-907); the admin is not in it unless named. */
  create: (body: { name: string; description: string | null; visibility: number; firstChannelName: string; ownerIds: string[]; labelId?: string | null }) => request<Team>("POST", "/api/v1/admin/teams", body),
  /** A team with its settings, and changing them from outside it (T-898). */
  get: (teamId: string) => request<Team>("GET", `/api/v1/admin/teams/${teamId}`),
  update: (teamId: string, body: { name: string; description: string | null; visibility: number; settings: TeamSettings; labelId?: string }) => request<Team>("PUT", `/api/v1/admin/teams/${teamId}`, body),
  renew: (teamId: string) => request<Team>("POST", `/api/v1/admin/teams/${teamId}/renew`),
  members: (teamId: string) => request<TeamMember[]>("GET", `/api/v1/admin/teams/${teamId}/members`),
  setArchived: (teamId: string, archived: boolean) => request<boolean>("PUT", `/api/v1/admin/teams/${teamId}/archived`, { archived }),
  remove: (teamId: string) => request<boolean>("DELETE", `/api/v1/admin/teams/${teamId}`),
  restore: (teamId: string) => request<boolean>("POST", `/api/v1/admin/teams/${teamId}/restore`),
  /** Who manages tags in the organisation's teams (T-895). */
  tagging: () => request<TagManagement>("GET", "/api/v1/admin/teams/tagging"),
  setTagging: (value: TagManagement) => request<TagManagement>("PUT", "/api/v1/admin/teams/tagging", value),
  /** The team expiration policy (T-741): lifetime in days, null when off. */
  expiration: () => request<{ lifetimeDays: number | null }>("GET", "/api/v1/admin/teams/expiration"),
  setExpiration: (lifetimeDays: number | null) => request<{ lifetimeDays: number | null }>("PUT", "/api/v1/admin/teams/expiration", { lifetimeDays }),
  setMember: (teamId: string, userId: string, role: number) => request<TeamMember[]>("PUT", `/api/v1/admin/teams/${teamId}/members/${userId}`, { role }),
  removeMember: (teamId: string, userId: string) => request<boolean>("DELETE", `/api/v1/admin/teams/${teamId}/members/${userId}`),
  /** A private or shared channel's own people (T-230): role 0 owner, 1 member. */
  channelMembers: (teamId: string, channelId: string) =>
    request<AdminChannelMember[]>("GET", `/api/v1/admin/teams/${teamId}/channels/${channelId}/members`),
  setChannelMember: (teamId: string, channelId: string, userId: string, role: number) =>
    request<AdminChannelMember[]>("PUT", `/api/v1/admin/teams/${teamId}/channels/${channelId}/members/${userId}`, { role }),
  removeChannelMember: (teamId: string, channelId: string, userId: string) =>
    request<boolean>("DELETE", `/api/v1/admin/teams/${teamId}/channels/${channelId}/members/${userId}`),
};
