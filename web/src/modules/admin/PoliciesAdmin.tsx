import { useQuery, useQueryClient } from "@tanstack/react-query";
import { meetingTemplatesApi } from "../../api/meetingTemplates";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { api, ApiError } from "../../api/client";
import { BlockedExternalUsers } from "./BlockedExternalUsers";
import { PolicyType, policiesApi, type DirectoryGroup, type EffectivePolicy, type MeetingSettings as MeetingSettingsData, type Policy } from "../../api/policies";
import type { Person } from "../../api/types";
import { BUILT_IN_APPS } from "../apps/appAccess";
import { appsApi } from "../../api/apps";
import { botsApi } from "../../api/bots";
import { railApps } from "../../layout/apps";
import { DEFAULT_WATERMARK_OPACITY, Watermark } from "../../media/Watermark";
import { ConsentMessage } from "../../media/ConsentMessage";

/** The watermark settings shown with a preview under their pattern (T-759: "To set the watermark pattern or transparency, or see a preview"). */
const WATERMARK_PREVIEWS: Record<string, string> = {
  watermarkForScreenSharingPattern: "watermarkForScreenSharingOpacity",
  watermarkForCameraVideoPattern: "watermarkForCameraVideoOpacity",
};

/** One setting of a policy type, as the form shows it; an absent key means "the platform's value". */
type Field = { key: string; kind: "bool" } | { key: string; kind: "number"; min: number; max: number } | { key: string; kind: "choice"; options: string[] }
  | { key: string; kind: "list"; when?: [key: string, value: string] } | { key: string; kind: "set"; options: readonly string[] } | { key: string; kind: "text"; max: number }
  | { key: string; kind: "order"; options: readonly string[]; label: (option: string) => string };

/** The settings of each type BlueChat applies (server: PolicySettingsSchemas, docs/00 D51). */
export const POLICY_FIELDS: Record<number, Field[]> = {
  [PolicyType.Messaging]: [
    { key: "allowEditSentMessages", kind: "bool" }, { key: "allowDeleteSentMessages", kind: "bool" }, { key: "allowRemoveGroupChatMembers", kind: "bool" },
    { key: "readReceipts", kind: "choice", options: ["UserControlled", "OnForEveryone", "OffForEveryone"] }, { key: "allowUrgentMessages", kind: "bool" },
    { key: "allowUrlPreviews", kind: "bool" }, { key: "allowCustomEmojis", kind: "bool" }, { key: "allowUploadCustomEmojis", kind: "bool" }, { key: "allowStickers", kind: "bool" }, { key: "allowUploadStickers", kind: "bool" }, { key: "allowUserFeedback", kind: "bool" }, { key: "allowReadingView", kind: "bool" }, { key: "allowUserDeleteChat", kind: "bool" }, { key: "allowOwnerDeleteMessage", kind: "bool" }, { key: "usersCanDeleteBotMessages", kind: "bool" }, { key: "allowCustomGroupChatAvatars", kind: "bool" },
    { key: "allowUserChat", kind: "bool" }, { key: "allowChatWithGroup", kind: "bool" },
    { key: "allowGroupChatJoinLinks", kind: "bool" }, { key: "allowPasteInternetImage", kind: "bool" },
    { key: "allowRoleBasedChatPermissions", kind: "bool" },
    { key: "chatPermissionRole", kind: "choice", options: ["Restricted", "Limited", "Full"] },
    { key: "allowFullChatPermissionUserToDeleteAnyMessage", kind: "bool" },
    { key: "allowSecurityEndUserReporting", kind: "bool" }, { key: "allowPriorityAccountChatControl", kind: "bool" }, { key: "allowCommunicationComplianceEndUserReporting", kind: "bool" }, { key: "allowVideoMessages", kind: "bool" }, { key: "audioMessageEnabledType", kind: "choice", options: ["ChatsAndChannels", "ChatsOnly", "Disabled"] }, { key: "allowScheduleSendSuggestions", kind: "bool" }, { key: "blockedFileExtensions", kind: "list" },
    { key: "allowDeleteCustomEmojis", kind: "bool" }, { key: "maxChatFileMegabytes", kind: "number", min: 1, max: 250000 },
  ],
  [PolicyType.Teams]: [{ key: "allowCreateTeams", kind: "bool" }, { key: "websiteTabDomains", kind: "list" },
    { key: "allowPrivateChannelCreation", kind: "bool" }, { key: "allowSharedChannelCreation", kind: "bool" },
    // T-812: private teams found in search; org-wide teams (admins only, D84).
    { key: "enablePrivateTeamDiscovery", kind: "bool" }, { key: "allowOrgWideTeamCreation", kind: "bool" },
    // T-813: shared channels with other organisations.
    { key: "allowChannelSharingToExternalUser", kind: "bool" }, { key: "allowUserToParticipateInExternalSharedChannel", kind: "bool" },
    // T-923: a sensitivity label on every new team.
    { key: "requireTeamLabel", kind: "bool" },
    // Templates hidden from the policy's people (T-051): every template, built-in and the organisation's, by name.
    { key: "hiddenTeamTemplates", kind: "set", options: [] }],
  [PolicyType.AppPermission]: [{ key: "blockedApps", kind: "set", options: BUILT_IN_APPS }],
  // The app bar (T-237): pinned apps in order; nothing chosen leaves the platform's value (every app, BlueChat's order).
  [PolicyType.AppSetup]: [{ key: "pinnedApps", kind: "order", options: railApps.map((a) => a.key), label: (o) => `nav.${o}` },
    { key: "userPinning", kind: "bool" }, { key: "uploadCustomApps", kind: "bool" },
    // Bots installed for the policy's people (T-237), by name: the organisation's enabled bots.
    { key: "installedBots", kind: "set", options: [] }],
  [PolicyType.Meeting]: [
    { key: "allowCloudRecording", kind: "bool" }, { key: "newMeetingRecordingExpirationDays", kind: "number", min: -1, max: 99999 },
    { key: "requirePreMeetingConsent", kind: "bool" }, { key: "preMeetingConsentTitle", kind: "text", max: 100 },
    { key: "preMeetingConsentMessage", kind: "text", max: 1500 },
    // T-1045: people using BlueChat in one of these languages read its own text instead.
    { key: "preMeetingConsentTitleEnglish", kind: "text", max: 100 }, { key: "preMeetingConsentMessageEnglish", kind: "text", max: 1500 },
    { key: "preMeetingConsentTitleVietnamese", kind: "text", max: 100 }, { key: "preMeetingConsentMessageVietnamese", kind: "text", max: 1500 },
    { key: "allowAnonymousUsersToJoinMeeting", kind: "bool" }, { key: "allowAnonymousUsersToStartMeeting", kind: "bool" }, { key: "allowMeetNow", kind: "bool" },
    { key: "allowPrivateMeetingScheduling", kind: "bool" }, { key: "allowChannelMeetingScheduling", kind: "bool" },
    { key: "autoAdmittedUsers", kind: "choice", options: ["OrganizerOnly", "InvitedUsers", "EveryoneInCompany", "Everyone"] },
    { key: "designatedPresenterRoleMode", kind: "choice", options: ["OrganizerOnlyUserOverride", "EveryoneInCompanyUserOverride", "EveryoneUserOverride"] },
    { key: "allowIPAudio", kind: "bool" }, { key: "allowIPVideo", kind: "bool" },
    { key: "ipVideoMode", kind: "choice", options: ["EnabledOutgoingIncoming", "Disabled"] },
    { key: "ipAudioMode", kind: "choice", options: ["EnabledOutgoingIncoming", "Disabled"] },
    { key: "screenSharingMode", kind: "choice", options: ["Disabled", "SingleApplication", "EntireScreen"] },
    { key: "mediaBitRateKb", kind: "number", min: 30, max: 100000 },
    { key: "usersCanAdmitFromLobby", kind: "choice", options: ["OrganizersAndPresenters", "OrganizersOnly"] },
    { key: "captchaVerificationForMeetingJoin", kind: "choice", options: ["NotRequired", "AnonymousUsersAndUntrustedOrganizations"] },
    // T-768: "Explicit consent, requires participant agreement."
    { key: "explicitRecordingConsent", kind: "choice", options: ["Disabled", "Enabled"] },
    // T-770: "Disabled, prevents the option to be enabled in Meeting Options."
    { key: "liveInterpretationEnabledType", kind: "choice", options: ["DisabledUserOverride", "Disabled"] },
    // "End-to-end meeting encryption" (T-791): organisers may turn it on (the default), or not.
    { key: "meetingEndToEndEncryption", kind: "choice", options: ["DisabledUserOverride", "Disabled"] },
    // T-797: CART captions on by default, off by default (the default), or not at all.
    { key: "allowCartCaptionsScheduling", kind: "choice", options: ["DisabledUserOverride", "EnabledUserOverride", "Disabled"] },
    // T-800 "Include attendees in the report", T-801 "Attendee information".
    // T-802 "Organizers can chat with lobby participants".
    { key: "lobbyChat", kind: "bool" },
    { key: "allowTrackingInReport", kind: "choice", options: ["AttendeesOptOut", "AttendeesOptIn", "Always", "Never"] },
    { key: "infoShownInReportMode", kind: "choice", options: ["FullInformation", "IdentityOnly"] },
    { key: "externalBotAccessMode", kind: "choice", options: ["AllowBots", "RequireApprovalWhenDetected", "BlockDetectedBots"] },
    { key: "hiddenMeetingTemplates", kind: "set", options: [] }, { key: "requireMeetingLabel", kind: "bool" },
    { key: "allowMeetingReactions", kind: "bool" }, { key: "realTimeText", kind: "bool" }, { key: "allowAnnotations", kind: "bool" }, { key: "allowBreakoutRooms", kind: "bool" },
    { key: "allowSharedNotes", kind: "bool" },
    { key: "streamingAttendeeMode", kind: "bool" },
    { key: "allowEngagementReport", kind: "choice", options: ["Enabled", "Disabled", "ForceEnabled"] },
    { key: "allowedUsersForMeetingDetails", kind: "choice", options: ["UsersAllowedToByPassTheLobby", "Everyone", "None"] },
    { key: "copyRestriction", kind: "bool" }, { key: "qnAEngagementMode", kind: "choice", options: ["Enabled", "Disabled"] },
    { key: "passcodeComplexity", kind: "choice", options: ["Default", "NumericOnly"] }, { key: "allowPrivateMeetNow", kind: "bool" },
    { key: "meetingChatEnabled", kind: "bool" }, { key: "anonymousMeetingChat", kind: "bool" }, { key: "autoRecording", kind: "bool" },
    { key: "whoCanRecordAndTranscribeDefaultOption", kind: "choice", options: ["OrganizersAndPresentersOnly", "OrganizersAndCoOrganizersOnly"] },
    { key: "whoCanRecordAndTranscribeAllowOverride", kind: "bool" }, { key: "attendeeIdentityMasking", kind: "bool" },
    { key: "allowWatermarkForScreenSharing", kind: "bool" }, { key: "allowWatermarkForCameraVideo", kind: "bool" },
    { key: "watermarkForScreenSharingOpacity", kind: "number", min: 5, max: 80 },
    { key: "watermarkForScreenSharingPattern", kind: "choice", options: ["Tiled", "Centered"] },
    { key: "watermarkForCameraVideoOpacity", kind: "number", min: 5, max: 80 },
    { key: "watermarkForCameraVideoPattern", kind: "choice", options: ["Tiled", "Centered"] },
    { key: "participantNameChange", kind: "bool" }, { key: "limitPresenterRolePermissions", kind: "bool" },
    { key: "channelRecordingDownload", kind: "choice", options: ["Allow", "Block"] },
    { key: "anonymousUserAuthenticationMethod", kind: "choice", options: ["OneTimePasscode", "None"] },
    { key: "externalMeetingJoin", kind: "choice", options: ["EnabledForAnyone", "EnabledForTrustedOrgs", "Disabled"] },
    { key: "meetingInviteLanguages", kind: "set", options: ["en", "vi"] },
  ],
  [PolicyType.Calling]: [{ key: "allowPrivateCalling", kind: "bool" }, { key: "busyOnBusy", kind: "choice", options: ["Disabled", "Enabled", "Unanswered", "UserOverride"] },
    { key: "allowCallForwardingToUser", kind: "bool" }, { key: "allowCallGroups", kind: "bool" }, { key: "allowDelegation", kind: "bool" },
    { key: "allowCloudRecordingForCalls", kind: "bool" }, { key: "callRecordingExpirationDays", kind: "number", min: -1, max: 99999 },
    { key: "musicOnHoldEnabledType", kind: "choice", options: ["Enabled", "Disabled", "UserOverride"] },
    { key: "realTimeText", kind: "bool" },
    { key: "allowVoicemail", kind: "choice", options: ["UserOverride", "AlwaysEnabled", "AlwaysDisabled"] },
    // End-to-end encrypted one-on-one calls (T-790): off, or each person may turn them on in Settings > Privacy.
    { key: "callingEndtoEndEncryptionEnabledType", kind: "choice", options: ["Disabled", "PeopleMayTurnOn"] },
    // T-803 ReceiveSurveysMode: the call quality survey.
    { key: "receiveSurveysMode", kind: "choice", options: ["Enabled", "SurveysOptOut", "Disabled"] },
    // T-806: a sound when recording starts or stops.
    { key: "recordingAndTranscriptionAudioNotification", kind: "choice", options: ["Disabled", "Enabled"] },
    // T-808: calls from people of other organisations.
    { key: "inboundFederatedCallRoutingTreatment", kind: "choice", options: ["RegularIncoming", "Unanswered"] }],
  [PolicyType.Events]: [
    { key: "allowWebinars", kind: "bool" }, { key: "allowTownhalls", kind: "bool" },
    { key: "eventAccessType", kind: "choice", options: ["Everyone", "EveryoneInCompanyExcludingGuests"] },
    { key: "townhallEventAttendeeAccess", kind: "choice", options: ["Everyone", "EveryoneInCompanyExcludingGuests"] },
    { key: "recordingForWebinar", kind: "bool" }, { key: "recordingForTownhall", kind: "bool" },
    // T-809: which webinars may publish their recording to registrants (BlueChat has no invite-only webinars).
    { key: "allowedWebinarTypesForRecordingPublish", kind: "choice", options: ["Everyone", "EveryoneInCompanyIncludingGuests", "None"] },
    // T-1044: which town halls may; invite-only ones exist (only the invited come in).
    { key: "allowedTownhallTypesForRecordingPublish", kind: "choice", options: ["Everyone", "EveryoneInCompanyIncludingGuests", "InviteOnly", "None"] },
    // T-811: a town hall's polls reach its attendees.
    { key: "broadcastPremiumApps", kind: "bool" },
    { key: "allowEngagementReport", kind: "choice", options: ["Enabled", "Disabled", "ForceEnabled", "ForceDisabled"] },
    { key: "townhallChatExperience", kind: "choice", options: ["Optimized", "None"] },
    { key: "townhallMaxResolution", kind: "choice", options: ["MicrosoftManaged", "Max720p", "Max1080p"] },
    { key: "highBitrateForTownhall", kind: "choice", options: ["Disabled", "Enabled"] },
    { key: "allowedQuestionTypesInRegistrationForm", kind: "choice", options: ["AllQuestions", "DefaultAndPredefinedOnly", "DefaultOnly"] },
    { key: "allowEmailEditing", kind: "bool" },
    { key: "infoShownInReportMode", kind: "choice", options: ["FullInformation", "IdentityOnly"] },
  ],
  [PolicyType.Guest]: [
    { key: "allowGuestAccess", kind: "bool" }, { key: "allowPrivateCalling", kind: "bool" }, { key: "allowVideo", kind: "bool" },
    { key: "screenSharing", kind: "choice", options: ["Disabled", "SingleApplication", "EntireScreen"] }, { key: "allowMeetNow", kind: "bool" },
    { key: "allowEditSentMessages", kind: "bool" }, { key: "allowDeleteSentMessages", kind: "bool" }, { key: "allowChat", kind: "bool" },
    // T-817: guest messaging settings.
    { key: "allowStickers", kind: "bool" }, { key: "allowUserDeleteChat", kind: "bool" }, { key: "usersCanDeleteBotMessages", kind: "bool" },
  ],
  // External access per person (T-239): the organisation's own setting is BlueID's.
  [PolicyType.ExternalAccess]: [{ key: "allowExternalChat", kind: "bool" },
    // T-900: domains for the policy's people, within what the organisation allows; at most 100 each.
    { key: "communicationWithExternalOrgs", kind: "choice", options: ["AllowSpecificExternalDomains", "BlockSpecificExternalDomains"] },
    { key: "allowedExternalDomains", kind: "list", when: ["communicationWithExternalOrgs", "AllowSpecificExternalDomains"] },
    { key: "blockedExternalDomains", kind: "list", when: ["communicationWithExternalOrgs", "BlockSpecificExternalDomains"] }],
};

const TYPES = [PolicyType.Messaging, PolicyType.Meeting, PolicyType.Calling, PolicyType.Events, PolicyType.Guest, PolicyType.ExternalAccess, PolicyType.Teams, PolicyType.AppPermission, PolicyType.AppSetup];
const typeName = (type: number) => (type === PolicyType.Messaging ? "messaging" : type === PolicyType.Meeting ? "meeting"
  : type === PolicyType.Calling ? "calling" : type === PolicyType.Events ? "events" : type === PolicyType.Guest ? "guest"
  : type === PolicyType.ExternalAccess ? "externalAccess"
  : type === PolicyType.AppPermission ? "apps" : type === PolicyType.AppSetup ? "appSetup" : "teams");

/**
 * The organisation's policies (spec §10.2, T-231–T-238): per type, its policies, the default, editing their settings,
 * assigning people; and who has what (effective policies of one person).
 */

/** Choices labelled for their setting that store a shared value (T-790, T-800). */
const CHOICE_VALUES: Record<string, string> = {
  PeopleMayTurnOn: "DisabledUserOverride", AttendeesOptOut: "EnabledUserOverride", AttendeesOptIn: "DisabledUserOverride", SurveysOptOut: "EnabledUserOverride",
};

export function PoliciesAdmin({ canEdit }: { canEdit: boolean }) {
  const { t } = useTranslation();
  const [type, setType] = useState<number>(PolicyType.Messaging);
  const queryClient = useQueryClient();
  const policies = useQuery({ queryKey: ["admin-policies", type], queryFn: () => policiesApi.list(type) });
  const [editing, setEditing] = useState<Policy | "new" | null>(null);
  const [assigning, setAssigning] = useState<Policy | null>(null);
  const [error, setError] = useState<string | null>(null);
  const run = (work: Promise<unknown>) => {
    setError(null);
    return work.then(() => queryClient.invalidateQueries({ queryKey: ["admin-policies"] }))
      .catch((e: unknown) => { setError(e instanceof ApiError && e.title ? e.title : t("error.generic")); throw e; });
  };
  return (
    <section className="bc-admin-section" aria-label={t("admin.policies.title")}>
      <h2>{t("admin.policies.title")}</h2>
      <div role="tablist" className="bc-admin-tabs">
        {TYPES.map((k) => <button key={k} type="button" role="tab" aria-selected={type === k} onClick={() => { setType(k); setEditing(null); setAssigning(null); }}>
          {t(`admin.policies.type.${typeName(k)}`)}</button>)}
      </div>
      {error && <p role="alert">{error}</p>}
      <ul className="bc-admin-list">
        {(policies.data ?? []).map((p) => <li key={p.id}>
          <strong>{p.name}</strong>{p.isDefault && <span className="bc-admin-badge">{t("admin.policies.default")}</span>}
          <span> · {t("admin.policies.assigned", { count: p.assigned })}</span>
          {canEdit && <span className="bc-admin-actions">
            <button type="button" onClick={() => setEditing(p)}>{t("admin.policies.edit")}</button>
            {!p.isDefault && <button type="button" onClick={() => void run(policiesApi.makeDefault(p.id)).catch(() => undefined)}>{t("admin.policies.makeDefault")}</button>}
            <button type="button" onClick={() => setAssigning(p)}>{t("admin.policies.assign")}</button>
            {!p.isDefault && <button type="button" onClick={() => { if (window.confirm(t("admin.policies.confirmDelete", { name: p.name }))) void run(policiesApi.remove(p.id)).catch(() => undefined); }}>
              {t("admin.policies.delete")}</button>}
          </span>}
        </li>)}
      </ul>
      {policies.data?.length === 0 && <p>{t("admin.policies.none")}</p>}
      {canEdit && editing === null && <button type="button" onClick={() => setEditing("new")}>{t("admin.policies.new")}</button>}
      {editing !== null && <PolicyEditor key={editing === "new" ? "new" : editing.id} type={type} policy={editing === "new" ? null : editing}
        onSave={(name, settings) => run(editing === "new" ? policiesApi.create(type, name, settings) : policiesApi.update(editing.id, type, name, settings))
          .then(() => setEditing(null))} onCancel={() => setEditing(null)} />}
      {assigning && <AssignPeople policy={assigning} onAssign={(ids) => run(policiesApi.assign(assigning.id, ids)).then(() => setAssigning(null))}
        onCancel={() => setAssigning(null)} />}
      <GroupAssignments type={type} policies={policies.data ?? []} canEdit={canEdit} run={run} />
      {type === PolicyType.Messaging && <MessagingSettings canEdit={canEdit} />}
      {type === PolicyType.ExternalAccess && <BlockedExternalUsers canEdit={canEdit} />}
      {type === PolicyType.Meeting && <MeetingSettings canEdit={canEdit} />}
      <EffectiveLookup canEdit={canEdit} />
    </section>
  );
}

function PolicyEditor({ type, policy, onSave, onCancel }: { type: number; policy: Policy | null;
  onSave: (name: string, settings: Record<string, unknown>) => Promise<unknown>; onCancel: () => void }) {
  const { t } = useTranslation();
  const [name, setName] = useState(policy?.name ?? "");
  const [values, setValues] = useState<Record<string, unknown>>(policy?.settings ?? {});
  // The organisation's own apps may be blocked too, as app:<id> (T-214, D87).
  const tenantApps = useQuery({ queryKey: ["admin-apps"], queryFn: appsApi.list, enabled: type === PolicyType.AppPermission });
  const bots = useQuery({ queryKey: ["available-bots"], queryFn: botsApi.available, enabled: type === PolicyType.AppSetup });
  const templates = useQuery({ queryKey: ["admin-team-templates"], queryFn: api.allTeamTemplates, enabled: type === PolicyType.Teams });
  const meetingTemplates = useQuery({ queryKey: ["admin-meeting-templates"], queryFn: meetingTemplatesApi.all, enabled: type === PolicyType.Meeting });
  const set = (key: string, value: unknown) => setValues((v) => {
    const next = { ...v };
    if (value === undefined) delete next[key]; else next[key] = value;
    return next;
  });
  return (
    <form className="bc-admin-form" aria-label={t("admin.policies.editor")} onSubmit={(e) => { e.preventDefault(); void onSave(name.trim(), values).catch(() => undefined); }}>
      <label>{t("admin.policies.name")}<input value={name} maxLength={200} onChange={(e) => setName(e.target.value)} /></label>
      {POLICY_FIELDS[type]!.map((f) => {
        const label = t(`admin.policies.setting.${f.key}`);
        const value = values[f.key];
        if (f.kind === "bool") {
          return <label key={f.key}>{label}
            <select value={value === undefined ? "" : String(value)} onChange={(e) => set(f.key, e.target.value === "" ? undefined : e.target.value === "true")}>
              <option value="">{t("admin.policies.platform")}</option><option value="true">{t("admin.policies.on")}</option><option value="false">{t("admin.policies.off")}</option>
            </select></label>;
        }
        if (f.kind === "choice") {
          const opacity = WATERMARK_PREVIEWS[f.key];
          const select = <label key={f.key}>{label}
            <select value={value === undefined ? "" : String(value)} onChange={(e) => set(f.key, e.target.value || undefined)}>
              <option value="">{t("admin.policies.platform")}</option>
              {f.options.map((o) => <option key={o} value={CHOICE_VALUES[o] ?? o}>{t(`admin.policies.choice.${o}`)}</option>)}
            </select></label>;
          if (!opacity) return select;
          const shown = values[opacity];
          return [select, <figure key={`${f.key}-preview`} className="bc-watermark-preview">
            <div className="bc-watermark-preview-picture">
              <Watermark text={t("admin.policies.watermarkSample")} pattern={typeof value === "string" ? value : "Tiled"}
                opacity={typeof shown === "number" ? shown : DEFAULT_WATERMARK_OPACITY} />
            </div>
            <figcaption>{t("admin.policies.watermarkPreview")}</figcaption>
          </figure>];
        }
        if (f.kind === "number") {
          return <label key={f.key}>{label}
            <input type="number" min={f.min} max={f.max} placeholder={t("admin.policies.platform")} value={value === undefined ? "" : String(value)}
              onChange={(e) => set(f.key, e.target.value === "" ? undefined : Number(e.target.value))} /></label>;
        }
        if (f.kind === "text") {
          const text = <label key={f.key}>{label}
            <textarea maxLength={f.max} rows={f.max <= 200 ? 1 : 4} placeholder={t("admin.policies.platform")} value={typeof value === "string" ? value : ""}
              onChange={(e) => set(f.key, e.target.value.trim() === "" ? undefined : e.target.value)} /></label>;
          // The message to agree to before joining as people will read it (T-1045).
          if (!f.key.startsWith("preMeetingConsentMessage") || typeof value !== "string") return text;
          const title = values[f.key.replace("Message", "Title")];
          return [text, <figure key={`${f.key}-preview`} className="bc-consent-preview">
            <strong>{typeof title === "string" ? title : t("call.consentTitle")}</strong>
            <ConsentMessage text={value} />
            <figcaption>{t("admin.policies.consentPreview")}</figcaption>
          </figure>];
        }
        if (f.kind === "order") {
          // Ticked apps are pinned, in the order shown; arrows move a pinned app.
          const chosen = Array.isArray(value) ? value as string[] : [];
          const rest = f.options.filter((o) => !chosen.includes(o));
          const move = (at: number, by: -1 | 1) => {
            const next = [...chosen];
            [next[at], next[at + by]] = [next[at + by]!, next[at]!];
            set(f.key, next);
          };
          return <fieldset key={f.key}><legend>{label}</legend>
            {[...chosen, ...rest].map((o) => {
              const at = chosen.indexOf(o);
              return <div key={o}>
                <label><input type="checkbox" checked={at >= 0} onChange={(e) => {
                  const next = e.target.checked ? [...chosen, o] : chosen.filter((c) => c !== o);
                  set(f.key, next.length ? next : undefined);
                }} />{t(f.label(o))}</label>
                {at > 0 && <button type="button" aria-label={t("admin.policies.moveUp", { name: t(f.label(o)) })} onClick={() => move(at, -1)}>↑</button>}
                {at >= 0 && at < chosen.length - 1 && <button type="button" aria-label={t("admin.policies.moveDown", { name: t(f.label(o)) })}
                  onClick={() => move(at, 1)}>↓</button>}
              </div>;
            })}
          </fieldset>;
        }
        if (f.kind === "set") {
          // Each ticked option is in the list; nothing ticked leaves the platform's value (nothing blocked).
          const chosen = Array.isArray(value) ? value as string[] : [];
          const options: [string, string][] = [...f.options.map((o): [string, string] => [o, t(`admin.policies.choice.${o}`)]),
            ...(f.key === "blockedApps" ? (tenantApps.data ?? []).map((app): [string, string] => [`app:${app.id}`, app.name]) : []),
            ...(f.key === "installedBots" ? (bots.data ?? []).map((bot): [string, string] => [bot.id, bot.name]) : []),
            ...(f.key === "hiddenTeamTemplates" ? (templates.data ?? []).map((template): [string, string] => [template.id, template.name]) : []),
            ...(f.key === "hiddenMeetingTemplates" ? (meetingTemplates.data ?? []).map((template): [string, string] => [template.id, template.name]) : [])];
          return <fieldset key={f.key}><legend>{label}</legend>
            {options.map(([o, text]) => <label key={o}><input type="checkbox" checked={chosen.includes(o)}
              onChange={(e) => {
                const next = e.target.checked ? [...chosen, o] : chosen.filter((c) => c !== o);
                set(f.key, next.length ? next : undefined);
              }} />{text}</label>)}
          </fieldset>;
        }
        if (f.when && values[f.when[0]] !== f.when[1]) return null;
        return <label key={f.key}>{label}
          <ListInput placeholder={t("admin.policies.platform")} value={Array.isArray(value) ? value as string[] : []}
            onChange={(items) => set(f.key, items.length ? items : undefined)} /></label>;
      })}
      <div className="bc-admin-actions">
        <button type="submit" className="bc-primary" disabled={!name.trim()}>{t("admin.policies.save")}</button>
        <button type="button" onClick={onCancel}>{t("admin.policies.cancel")}</button>
      </div>
    </form>
  );
}

/** A comma-separated list; the text stays as typed, so a comma can be followed by the next item. */
function ListInput({ value, placeholder, onChange }: { value: string[]; placeholder: string; onChange: (items: string[]) => void }) {
  const [text, setText] = useState(value.join(", "));
  return <input placeholder={placeholder} value={text} onChange={(e) => {
    setText(e.target.value);
    onChange(e.target.value.split(",").map((s) => s.trim()).filter(Boolean));
  }} />;
}

export function PersonSearch({ onPick, label }: { onPick: (p: Person) => void; label: string }) {
  const { t } = useTranslation();
  const [query, setQuery] = useState("");
  const found = useQuery({ queryKey: ["admin-people", query], queryFn: () => api.people(query), enabled: query.trim().length >= 2 });
  return <div>
    <label>{label}<input value={query} onChange={(e) => setQuery(e.target.value)} placeholder={t("admin.policies.searchPeople")} /></label>
    <ul>{(found.data ?? []).map((p) => <li key={p.userId}><button type="button" onClick={() => { onPick(p); setQuery(""); }}>{p.displayName}{p.email ? ` (${p.email})` : ""}</button></li>)}</ul>
  </div>;
}

function AssignPeople({ policy, onAssign, onCancel }: { policy: Policy; onAssign: (ids: string[]) => Promise<unknown>; onCancel: () => void }) {
  const { t } = useTranslation();
  const [people, setPeople] = useState<Person[]>([]);
  return <div className="bc-admin-form" role="group" aria-label={t("admin.policies.assignTo", { name: policy.name })}>
    <h3>{t("admin.policies.assignTo", { name: policy.name })}</h3>
    <PersonSearch label={t("admin.policies.people")} onPick={(p) => setPeople((list) => list.some((x) => x.userId === p.userId) ? list : [...list, p])} />
    <ul>{people.map((p) => <li key={p.userId}>{p.displayName} <button type="button" onClick={() => setPeople((l) => l.filter((x) => x.userId !== p.userId))}>×</button></li>)}</ul>
    <div className="bc-admin-actions">
      <button type="button" className="bc-primary" disabled={people.length === 0} onClick={() => void onAssign(people.map((p) => p.userId)).catch(() => undefined)}>
        {t("admin.policies.assign")}</button>
      <button type="button" onClick={onCancel}>{t("admin.policies.cancel")}</button>
    </div>
  </div>;
}

/**
 * Policies assigned to directory groups (T-238, D86), ranked per type: 1 is the highest. A person's own assignment wins; otherwise
 * the highest-ranked group they are a direct member of. A group has one assignment per type: change it by removing and adding again.
 */
function GroupAssignments({ type, policies, canEdit, run }: { type: number; policies: Policy[]; canEdit: boolean;
  run: (work: Promise<unknown>) => Promise<unknown> }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const rows = useQuery({ queryKey: ["admin-policy-groups", type], queryFn: () => policiesApi.groupAssignments(type), enabled: type !== PolicyType.AppPermission });
  const [query, setQuery] = useState("");
  const found = useQuery({ queryKey: ["admin-directory-groups", query], queryFn: () => policiesApi.directoryGroups(query), enabled: query.trim().length >= 2 });
  const [group, setGroup] = useState<DirectoryGroup | null>(null);
  const [policyId, setPolicyId] = useState("");
  const [rank, setRank] = useState("");
  const refresh = () => queryClient.invalidateQueries({ queryKey: ["admin-policy-groups"] });
  if (type === PolicyType.AppPermission) {
    return <p className="bc-admin-hint">{t("admin.policies.groups.unsupported")}</p>;
  }

  const chosen = policyId || policies[0]?.id || "";
  const add = () => void run(policiesApi.assignGroup(chosen, group!.id, rank.trim() ? Number(rank) : null))
    .then(() => { setGroup(null); setRank(""); return refresh(); }).catch(() => undefined);
  return <div className="bc-admin-form" role="group" aria-label={t("admin.policies.groups.title")}>
    <h3>{t("admin.policies.groups.title")}</h3>
    <p className="bc-admin-hint">{t("admin.policies.groups.hint")}</p>
    {(rows.data ?? []).length === 0 ? <p>{t("admin.policies.groups.none")}</p> : <table className="bc-admin-table">
      <thead><tr><th>{t("admin.policies.groups.rank")}</th><th>{t("admin.policies.groups.group")}</th><th>{t("admin.policies.policy")}</th>
        <th>{t("admin.policies.groups.members")}</th><th /></tr></thead>
      <tbody>{(rows.data ?? []).map((r) => <tr key={r.id}>
        <td>{r.rank}</td><td>{r.groupName}</td><td>{r.policyName}</td><td>{r.members}</td>
        <td>{canEdit && <button type="button" aria-label={t("admin.policies.groups.removeNamed", { name: r.groupName })}
          onClick={() => void run(policiesApi.removeGroup(r.id)).then(refresh).catch(() => undefined)}>{t("admin.policies.groups.remove")}</button>}</td>
      </tr>)}</tbody>
    </table>}
    {canEdit && policies.length > 0 && <div className="bc-admin-actions">
      <label>{t("admin.policies.policy")}<select value={chosen} onChange={(e) => setPolicyId(e.target.value)}>
        {policies.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}</select></label>
      {group ? <span>{group.displayName} <button type="button" aria-label={t("admin.policies.groups.clear")} onClick={() => setGroup(null)}>×</button></span>
        : <label>{t("admin.policies.groups.group")}<input value={query} onChange={(e) => setQuery(e.target.value)} placeholder={t("admin.policies.searchPeople")} /></label>}
      <label>{t("admin.policies.groups.rank")}<input type="number" min={1} value={rank} onChange={(e) => setRank(e.target.value)}
        placeholder={t("admin.policies.groups.rankLast")} /></label>
      <button type="button" className="bc-primary" disabled={!group || !chosen} onClick={add}>{t("admin.policies.groups.add")}</button>
    </div>}
    {canEdit && !group && <ul>{(found.data ?? []).map((g) => <li key={g.id}><button type="button" onClick={() => { setGroup(g); setQuery(""); }}>
      {g.displayName}{g.mail ? ` (${g.mail})` : ""} · {t("admin.policies.groups.memberCount", { count: g.members })}</button></li>)}</ul>}
  </div>;
}

function EffectiveLookup({ canEdit }: { canEdit: boolean }) {
  const { t } = useTranslation();
  const [person, setPerson] = useState<Person | null>(null);
  const queryClient = useQueryClient();
  const effective = useQuery({ queryKey: ["admin-effective", person?.userId], queryFn: () => policiesApi.effective(person!.userId), enabled: person !== null });
  const unassign = (e: EffectivePolicy) => void policiesApi.unassign(e.type, person!.userId)
    .then(() => queryClient.invalidateQueries({ queryKey: ["admin-effective"] })).then(() => queryClient.invalidateQueries({ queryKey: ["admin-policies"] }));
  return <div className="bc-admin-form" role="group" aria-label={t("admin.policies.lookup")}>
    <h3>{t("admin.policies.lookup")}</h3>
    <PersonSearch label={t("admin.policies.person")} onPick={setPerson} />
    {person && <table className="bc-admin-table">
      <caption>{person.displayName}</caption>
      <thead><tr><th>{t("admin.policies.kind")}</th><th>{t("admin.policies.policy")}</th><th /></tr></thead>
      <tbody>{(effective.data ?? []).map((e) => <tr key={e.type}>
        <td>{t(`admin.policies.type.${typeName(e.type)}`)}</td>
        <td>{e.policyName ?? t("admin.policies.platform")}{e.source === "group" && e.groupName ? ` (${t("admin.policies.groups.via", { name: e.groupName })})`
          : !e.assigned && e.policyName && ` (${t("admin.policies.default")})`}</td>
        <td>{canEdit && e.assigned && <button type="button" onClick={() => unassign(e)}>{t("admin.policies.unassign")}</button>}</td>
      </tr>)}</tbody>
    </table>}
  </div>;
}

/**
 * Organisation-wide messaging settings (T-743; Microsoft Learn "Block incoming chats from people inside your organization", updated 2026-02-04):
 * "The messaging setting and the messaging policy must both be enabled for a user to be able to block new incoming chats."
 */
/** The organisation's meeting settings (T-804; Set-CsTeamsMeetingConfiguration), for everyone rather than by policy. */
const INVITE_FIELDS = ["logoUrl", "legalUrl", "helpUrl", "footerText"] as const;
type InviteField = (typeof INVITE_FIELDS)[number];

function MeetingSettings({ canEdit }: { canEdit: boolean }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const settings = useQuery({ queryKey: ["admin-meeting-settings"], queryFn: policiesApi.meetingSettings });
  const [failed, setFailed] = useState(false);
  const [saved, setSaved] = useState(false);
  // The invitation fields being edited (T-819); null until the settings load.
  const [invite, setInvite] = useState<Record<InviteField, string> | null>(null);
  useEffect(() => {
    if (settings.data && invite === null) {
      setInvite(Object.fromEntries(INVITE_FIELDS.map((field) => [field, settings.data[field] ?? ""])) as Record<InviteField, string>);
    }
  }, [settings.data, invite]);
  if (!settings.data || !invite) return null;
  const save = (next: MeetingSettingsData) => {
    setFailed(false);
    setSaved(false);
    return policiesApi.setMeetingSettings(next).then((stored) => { queryClient.setQueryData(["admin-meeting-settings"], stored); return stored; })
      .catch(() => { setFailed(true); return null; });
  };
  const current = settings.data;
  const fields = Object.fromEntries(INVITE_FIELDS.map((field) => [field, invite[field].trim() || null])) as Record<InviteField, string | null>;
  return <section aria-label={t("admin.policies.meetingSettings")}>
    <h3>{t("admin.policies.meetingSettings")}</h3>
    <label><input type="checkbox" checked={current.feedbackSurveyForAnonymousUsers} disabled={!canEdit}
      onChange={(event) => void save({ ...current, feedbackSurveyForAnonymousUsers: event.target.checked })} />{" "}{t("admin.policies.guestSurveys")}</label>
    <p>{t("admin.policies.guestSurveysHelp")}</p>
    <label><input type="checkbox" checked={current.reportMeeting !== false} disabled={!canEdit}
      onChange={(event) => void save({ ...current, reportMeeting: event.target.checked })} />{" "}{t("admin.policies.reportMeeting")}</label>
    <p>{t("admin.policies.reportMeetingHelp")}</p>
    <label><input type="checkbox" checked={current.simultaneousSharing !== false} disabled={!canEdit}
      onChange={(event) => void save({ ...current, simultaneousSharing: event.target.checked })} />{" "}{t("admin.policies.simultaneousSharing")}</label>
    <p>{t("admin.policies.simultaneousSharingHelp")}</p>
    <form className="bc-admin-invite" aria-label={t("admin.policies.invite.title")} onSubmit={(event) => {
      event.preventDefault();
      void save({ ...current, ...fields }).then((stored) => setSaved(stored !== null));
    }}>
      <h4>{t("admin.policies.invite.title")}</h4>
      <p>{t("admin.policies.invite.help")}</p>
      {INVITE_FIELDS.map((field) => <label key={field}>{t(`admin.policies.invite.${field}`)}
        {field === "footerText"
          ? <textarea value={invite[field]} maxLength={1000} rows={3} disabled={!canEdit} onChange={(event) => setInvite({ ...invite, [field]: event.target.value })} />
          : <input type="url" value={invite[field]} placeholder="https://" maxLength={2048} disabled={!canEdit}
            onChange={(event) => setInvite({ ...invite, [field]: event.target.value })} />}
      </label>)}
      {canEdit && <button type="submit">{t("admin.policies.invite.save")}</button>}
      {saved && <p role="status">{t("admin.policies.invite.saved")}</p>}
    </form>
    {failed && <p role="alert">{t("error.generic")}</p>}
  </section>;
}

function MessagingSettings({ canEdit }: { canEdit: boolean }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const settings = useQuery({ queryKey: ["admin-messaging-settings"], queryFn: policiesApi.messagingSettings });
  const [failed, setFailed] = useState(false);
  const set = (priority: boolean, pronunciation?: boolean) => {
    setFailed(false);
    void (pronunciation === undefined ? policiesApi.setMessagingSettings(priority) : policiesApi.setMessagingSettings(priority, pronunciation)).then((saved) => queryClient.setQueryData(["admin-messaging-settings"], saved))
      .catch(() => setFailed(true));
  };
  if (!settings.data) return null;
  return <section aria-label={t("admin.policies.messagingSettings")}>
    <h3>{t("admin.policies.messagingSettings")}</h3>
    <label><input type="checkbox" checked={settings.data.priorityAccountChatControl} disabled={!canEdit} onChange={(event) => set(event.target.checked)} />
      {" "}{t("admin.policies.orgPriorityChatControl")}</label>
    <p>{t("admin.policies.orgPriorityChatControlHelp")}</p>
    {/* Name pronunciation (T-751): "If your administrator has turned on name pronunciation in your organization". */}
    <label><input type="checkbox" checked={settings.data.namePronunciation !== false} disabled={!canEdit}
      onChange={(event) => set(settings.data!.priorityAccountChatControl, event.target.checked)} />{" "}{t("admin.policies.namePronunciation")}</label>
    <p>{t("admin.policies.namePronunciationHelp")}</p>
    {/* E-mail to channels (T-754): "This feature needs to be turned on by your IT admin". */}
    <label><input type="checkbox" checked={settings.data.channelEmail !== false} disabled={!canEdit}
      onChange={(event) => {
        setFailed(false);
        void policiesApi.setChannelEmail(settings.data!.priorityAccountChatControl, event.target.checked)
          .then((saved) => queryClient.setQueryData(["admin-messaging-settings"], saved)).catch(() => setFailed(true));
      }} />{" "}{t("admin.policies.channelEmail")}</label>
    <p>{t("admin.policies.channelEmailHelp")}</p>
    {/* External access restrictions for chat participants (T-831; Message Center MC1423114: "disabled by default"). */}
    <label><input type="checkbox" checked={settings.data.externalChatParticipantRestrictions === true} disabled={!canEdit}
      onChange={(event) => {
        setFailed(false);
        void policiesApi.setExternalChatParticipantRestrictions(settings.data!.priorityAccountChatControl, event.target.checked)
          .then((saved) => queryClient.setQueryData(["admin-messaging-settings"], saved)).catch(() => setFailed(true));
      }} />{" "}{t("admin.policies.externalChatRestrictions")}</label>
    <p>{t("admin.policies.externalChatRestrictionsHelp")}</p>
    {/* Privacy mode (T-896; Set-CsPrivacyConfiguration EnablePrivacyMode). */}
    <label><input type="checkbox" checked={settings.data.presencePrivacyMode === true} disabled={!canEdit}
      onChange={(event) => {
        setFailed(false);
        void policiesApi.setPresencePrivacyMode(settings.data!.priorityAccountChatControl, event.target.checked)
          .then((saved) => queryClient.setQueryData(["admin-messaging-settings"], saved)).catch(() => setFailed(true));
      }} />{" "}{t("admin.policies.presencePrivacy")}</label>
    <p>{t("admin.policies.presencePrivacyHelp")}</p>
    {failed && <p role="alert">{t("error.generic")}</p>}
  </section>;
}
