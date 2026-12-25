import { request } from "./client";

/** Policy types as the server numbers them; only these have settings in BlueChat (docs/00 D51). */
export const PolicyType = { Messaging: 0, Meeting: 1, Calling: 2, Events: 3, AppPermission: 4, AppSetup: 5, Guest: 6, ExternalAccess: 7, Teams: 8 } as const;

export interface Policy { id: string; type: number; name: string; isDefault: boolean; settings: Record<string, unknown>; assigned: number }
/** source: assigned to the person, from their highest-ranked group (groupName), or the organisation's default (D86). */
export interface EffectivePolicy { type: number; policyId: string | null; policyName: string | null; assigned: boolean; settings: Record<string, unknown>;
  source?: "direct" | "group" | "default"; groupName?: string | null }
export interface DirectoryGroup { id: string; displayName: string; mail: string | null; members: number }
export interface PolicyGroupAssignment { id: string; type: number; policyId: string; policyName: string; groupId: string; groupName: string; rank: number; members: number }

export interface MessagingSettings { priorityAccountChatControl: boolean; namePronunciation: boolean; channelEmail?: boolean;
  /** T-831: people whose external access policy blocks other organisations cannot be added to group chats with external people. */
  externalChatParticipantRestrictions?: boolean;
  /** T-896: presence is never shown to other organisations. */
  presencePrivacyMode?: boolean }

export interface BlockedExternalUsers { enabled: boolean; addresses: string[] }

/** The organisation's meeting settings: guests' survey (T-804) and what meeting invitations carry (T-819, "Email invitation"). */
export interface MeetingSettings {
  feedbackSurveyForAnonymousUsers: boolean;
  logoUrl?: string | null;
  legalUrl?: string | null;
  helpUrl?: string | null;
  footerText?: string | null;
  /** "Report a concern" in meetings (T-820, ReportMeeting); on unless turned off. */
  reportMeeting?: boolean;
  /** Two people sharing their screens at once (T-959); on unless turned off. */
  simultaneousSharing?: boolean;
}

export const policiesApi = {
  list: (type: number) => request<Policy[]>("GET", `/api/v1/admin/policies?type=${type}`),
  create: (type: number, name: string, settings: Record<string, unknown>) => request<Policy>("POST", "/api/v1/admin/policies", { type, name, settings }),
  update: (id: string, type: number, name: string, settings: Record<string, unknown>) =>
    request<Policy>("PUT", `/api/v1/admin/policies/${id}`, { type, name, settings }),
  makeDefault: (id: string) => request<Policy>("PUT", `/api/v1/admin/policies/${id}/default`),
  remove: (id: string) => request<boolean>("DELETE", `/api/v1/admin/policies/${id}`),
  assign: (id: string, userIds: string[]) => request<Policy>("POST", `/api/v1/admin/policies/${id}/assignments`, { userIds }),
  unassign: (type: number, userId: string) => request<boolean>("DELETE", `/api/v1/admin/policies/assignments/${type}/${userId}`),
  groupAssignments: (type: number) => request<PolicyGroupAssignment[]>("GET", `/api/v1/admin/policies/groups?type=${type}`),
  assignGroup: (id: string, groupId: string, rank: number | null) =>
    request<PolicyGroupAssignment>("POST", `/api/v1/admin/policies/${id}/groups`, { groupId, rank }),
  removeGroup: (assignmentId: string) => request<boolean>("DELETE", `/api/v1/admin/policies/groups/${assignmentId}`),
  directoryGroups: (q: string) => request<DirectoryGroup[]>("GET", `/api/v1/admin/policies/directory-groups?q=${encodeURIComponent(q)}`),
  /** The organisation's messaging settings (T-743): priority account chat control is on only when this and the policy both are. */
  /** namePronunciation (T-751): people may record how they say their name for their profile card. */
  messagingSettings: () => request<MessagingSettings>("GET", "/api/v1/admin/messaging-settings"),
  setMessagingSettings: (priorityAccountChatControl: boolean, namePronunciation?: boolean) =>
    request<MessagingSettings>("PUT", "/api/v1/admin/messaging-settings", { priorityAccountChatControl, namePronunciation }),
  /** channelEmail (T-754): people may get e-mail addresses for channels. */
  setChannelEmail: (priorityAccountChatControl: boolean, channelEmail: boolean) =>
    request<MessagingSettings>("PUT", "/api/v1/admin/messaging-settings", { priorityAccountChatControl, channelEmail }),
  setExternalChatParticipantRestrictions: (priorityAccountChatControl: boolean, on: boolean) =>
    request<MessagingSettings>("PUT", "/api/v1/admin/messaging-settings", { priorityAccountChatControl, externalChatParticipantRestrictions: on }),
  setPresencePrivacyMode: (priorityAccountChatControl: boolean, on: boolean) =>
    request<MessagingSettings>("PUT", "/api/v1/admin/messaging-settings", { priorityAccountChatControl, presencePrivacyMode: on }),
  /** People of other organisations this one blocks (T-899), at most 200. */
  blockedExternalUsers: () => request<BlockedExternalUsers>("GET", "/api/v1/admin/external-access/blocked-users"),
  setBlockedExternalUsers: (value: BlockedExternalUsers) => request<BlockedExternalUsers>("PUT", "/api/v1/admin/external-access/blocked-users", value),
  /** The organisation's meeting settings (T-804): feedbackSurveyForAnonymousUsers, guests' survey when a meeting ends. */
  meetingSettings: () => request<MeetingSettings>("GET", "/api/v1/admin/meeting-settings"),
  /** The whole set: invitation fields left out are cleared. */
  setMeetingSettings: (settings: MeetingSettings) => request<MeetingSettings>("PUT", "/api/v1/admin/meeting-settings", settings),
  effective: (userId: string) => request<EffectivePolicy[]>("GET", `/api/v1/admin/policies/users/${userId}`),
};
