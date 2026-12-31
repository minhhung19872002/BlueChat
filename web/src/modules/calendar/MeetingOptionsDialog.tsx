import { useQuery } from "@tanstack/react-query";
import { useSession } from "../../store/session";
import { meetingTemplatesApi } from "../../api/meetingTemplates";
import { meetingLabelsApi } from "../../api/meetingLabels";
import { lockedBy, withLabel } from "../../api/meetingLabelOptions";
import { meetingThemesApi } from "../../api/meetingThemes";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { meetingsApi, type Meeting, type MeetingOptions } from "../../api/meetings";
import { PollDrafts } from "../chat/PollDrafts";
import "./CalendarWorkspace.css";
import { INTERPRETATION_LANGUAGES, languageName } from "../../media/interpretation";
import { SaveAsTemplate } from "./PersonalTemplates";

const BYPASS = ["Organizers", "Invited", "Organization", "Everyone"] as const;
const ADMITTERS = ["OrganizersAndPresenters", "Organizers"] as const;
const RECORDERS = ["OrganizersAndPresenters", "Organizers", "NoOne"] as const;
const RECORDING_ACCESS = ["Everyone", "Organizers", "Specific"] as const;
const PRESENTERS = ["Organizers", "Specific", "Organization", "Everyone"] as const;
const PRODUCTION = ["Organizers", "Presenters", "Specific"] as const;
const ATTENDEE_VIEW = ["On", "Preview", "Off"] as const;
const CHAT = ["On", "InMeetingOnly", "Off"] as const;
const SWITCHES = ["attendeeMic", "attendeeCamera", "reactions", "raiseHands", "simultaneousSharing", "qaOff", "qaModerated", "qaPresentersManage", "qaAnonymousPosts", "qaAnonymousComments", "qaRepliesOff", "qaQuestionsOff", "qaVotesOff", "letPeopleEditName", "recordAutomatically", "locked", "hideAttendeeNames", "verifyGuests", "showJoinInfo", "allowForwarding", "allowInviteForwarding", "allowTimeProposals", "preventScreenCapture", "endToEndEncryption", "preventCopying", "watermarkSharedContent", "watermarkVideo"] as const;

/**
 * Meeting options (T-148): the organiser chooses who goes straight in, who presents (specific people among the invitees),
 * attendee mic and camera, the chat, reactions, recording, locking, hidden names and forwarding. Others read them only.
 */
export function MeetingOptionsDialog({ meeting, me, onClose }: { meeting: Meeting; me: string | undefined; onClose: () => void }) {
  const { t } = useTranslation();
  const loaded = useQuery({ queryKey: ["meeting-options", meeting.id], queryFn: () => meetingsApi.options(meeting.id) });
  const [options, setOptions] = useState<MeetingOptions | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => { if (loaded.data) setOptions(loaded.data); }, [loaded.data]);
  const set = (change: Partial<MeetingOptions>) => setOptions((o) => (o ? { ...o, ...change } : o));
  const members = meeting.invitees.filter((i) => i.userId);
  // The organiser and co-organisers change the options; only the organiser picks the co-organisers (T-152).
  const organizer = meeting.organizerId === me;
  const canEdit = organizer || (!!me && (loaded.data?.coOrganizerIds ?? []).includes(me));
  // The sensitivity label (T-607): "Any meeting settings applied by the label can't be changed directly".
  const labels = useQuery({ queryKey: ["meeting-labels"], queryFn: meetingLabelsApi.list });
  const label = labels.data?.find((l) => l.id === options?.labelId);
  // The template it was scheduled with (T-608): what it locks cannot change, what it hides is not shown.
  const templateOf = useQuery({ queryKey: ["meeting-template", meeting.id], queryFn: () => meetingTemplatesApi.ofMeeting(meeting.id), enabled: !!options?.templateId });
  const template = templateOf.data ?? undefined;
  // "Require users to apply a label" (T-610): the label cannot be taken off.
  const labelRequired = useSession((s) => s.me?.requireMeetingLabel) === true;
  // My meeting policy without reactions (T-614): the meetings I organise have none.
  const reactionsOff = useSession((s) => s.me?.meetingReactions) === false && meeting.organizerId === me;
  // Attendance reports my meeting policy turns off or keeps on (T-617).
  // Webinars (4) and town halls (5) follow the events policy, whose Disabled only turns the default off (T-646).
  const meetingReport = useSession((s) => s.me?.engagementReport) ?? "Enabled";
  const eventReport = useSession((s) => s.me?.eventEngagementReport) ?? "Enabled";
  const townhallChat = useSession((s) => s.me?.townhallChat) !== false;
  const reportFixed = meeting.organizerId === me && (meeting.type === 4 || meeting.type === 5
    ? eventReport === "ForceEnabled" || eventReport === "ForceDisabled" : meetingReport !== "Enabled");
  // No "Prevent copying" (T-619) and no Q&A (T-620) where my meeting policy says so.
  const mine = meeting.organizerId === me;
  const copyOff = useSession((s) => s.me?.copyRestriction) === false && mine;
  const qaOff = useSession((s) => s.me?.meetingQa) === false && mine;
  // No automatic recording (T-624) and who records fixed (T-625) by my meeting policy.
  // Not offered when my policy turns automatic recording off, nor when it does not let me record at all (T-826; Message Center
  // MC1508234, updated 2026-11-10: "Organizers will only see automatic recording and transcription options allowed by their effective
  // Teams meeting policy"; recording and transcription both blocked: "The automatic setting is not shown"; BlueChat does not transcribe).
  const noAutoRecording = useSession((s) => s.me?.autoRecording === false || s.me?.cloudRecording === false) && mine;
  const recordersFixed = useSession((s) => s.me?.chooseRecorders) === false && mine;
  // Hidden attendee names not offered by my meeting policy (T-626).
  const noMasking = useSession((s) => s.me?.hideAttendeeNames) === false && mine;
  // Watermarks my meeting policy does not let me schedule (T-627).
  const noShareMark = useSession((s) => s.me?.watermarkSharedContent) === false && mine;
  const noVideoMark = useSession((s) => s.me?.watermarkVideo) === false && mine;
  // Editing display names not turned on by my meeting policy (T-664; off by default).
  const noRenaming = useSession((s) => s.me?.participantNameChange) !== true && mine;
  // Guests' one-time codes turned off by my meeting policy (T-668).
  const noGuestCodes = useSession((s) => s.me?.guestVerification) === false && mine;
  // "Disabled, prevents the option to be enabled in Meeting Options." (T-770)
  const noInterpretation = useSession((s) => s.me?.interpretation) === false && mine;
  // "End-to-end meeting encryption": "Not enabled" in my meeting policy (T-791).
  const noEndToEnd = useSession((s) => s.me?.endToEndMeetings) !== true && mine;
  // "AllowCartCaptionsScheduling" Disabled in my meeting policy (T-797).
  const noCart = useSession((s) => s.me?.cartCaptions) === false && mine;
  const locked = new Set<keyof MeetingOptions>([...lockedBy(label), ...(template?.locked ?? []), ...(reactionsOff ? ["reactions" as const] : []),
    ...(reportFixed ? ["attendanceReport" as const] : []), ...(copyOff ? ["preventCopying" as const] : []), ...(qaOff ? ["qaOff" as const] : []),
    ...(recordersFixed ? ["recorders" as const] : []), ...(noMasking && !loaded.data?.hideAttendeeNames ? ["hideAttendeeNames" as const] : []),
    ...(noShareMark ? ["watermarkSharedContent" as const] : []), ...(noVideoMark ? ["watermarkVideo" as const] : [])]);
  const hidden = new Set<keyof MeetingOptions>([...(template?.hidden ?? []), ...(noAutoRecording ? ["recordAutomatically" as const] : []),
    ...(noRenaming ? ["letPeopleEditName" as const] : []), ...(noGuestCodes ? ["verifyGuests" as const] : []),
    // A label that enforces it shows it, locked, whatever my policy (T-792).
    ...(noEndToEnd && label?.settings.endToEndEncryption !== true ? ["endToEndEncryption" as const] : [])]);

  const save = async () => {
    if (!options) return;
    setError(null);
    try {
      await meetingsApi.setOptions(meeting.id, options);
      onClose();
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : t("meeting.failed"));
    }
  };

  return (
    <div className="bc-meeting-dialog" role="dialog" aria-label={t("meetingOptions.title")}>
      <h2>{t("meetingOptions.title")}</h2>
      <p>{meeting.title}</p>
      {options && <fieldset disabled={!canEdit} className="bc-meeting-options">
        {template && <p className="bc-meeting-note" role="note">{t("meetingOptions.templateNote", { name: template.name })}</p>}
        {(labels.data?.length ?? 0) > 0 && !hidden.has("labelId") && <label>{t("meetingOptions.label")}
          <select value={options.labelId ?? ""} disabled={locked.has("labelId")} onChange={(e) => {
            const chosen = labels.data?.find((l) => l.id === e.target.value);
            setOptions((o) => (o ? (chosen ? withLabel(o, chosen) : { ...o, labelId: null }) : o));
          }}>
            <option value="" disabled={labelRequired}>{t("meetingOptions.labelNone")}</option>
            {labels.data?.map((l) => <option key={l.id} value={l.id}>{l.name}</option>)}
          </select>
        </label>}
        {label && locked.size > 0 && <p className="bc-meeting-note" role="note">{t("meetingOptions.labelLocked", { name: label.name })}</p>}
        {!hidden.has("lobbyBypass") && <label>{t("meetingOptions.lobbyBypass")}
          <select value={options.lobbyBypass} disabled={locked.has("lobbyBypass")} onChange={(e) => set({ lobbyBypass: e.target.value as MeetingOptions["lobbyBypass"] })}>
            {BYPASS.map((v) => <option key={v} value={v}>{t(`meetingOptions.bypass_${v}`)}</option>)}
          </select>
        </label>}
        {!hidden.has("lobbyAdmitters") && <label>{t("meetingOptions.lobbyAdmitters")}
          <select value={options.lobbyAdmitters ?? "OrganizersAndPresenters"} disabled={locked.has("lobbyAdmitters")} onChange={(e) => set({ lobbyAdmitters: e.target.value as NonNullable<MeetingOptions["lobbyAdmitters"]> })}>
            {ADMITTERS.map((v) => <option key={v} value={v}>{t(`meetingOptions.admitters_${v}`)}</option>)}
          </select>
        </label>}
        <label className="bc-meeting-switch"><input type="checkbox" checked={options.rejectLobby ?? false}
          onChange={(e) => set({ rejectLobby: e.target.checked })} />{t("meetingOptions.rejectLobby")}</label>
        {meeting.type === 4 && <label className="bc-meeting-switch"><input type="checkbox" checked={options.registrantsBypassLobby ?? false}
          onChange={(e) => set({ registrantsBypassLobby: e.target.checked })} />{t("meetingOptions.registrantsBypassLobby")}</label>}
        {!hidden.has("presenters") && <label>{t("meetingOptions.presenters")}
          <select value={options.presenters} disabled={locked.has("presenters")} onChange={(e) => set({ presenters: e.target.value as MeetingOptions["presenters"] })}>
            {/* Hidden attendee names need chosen presenters, not everyone (T-507). */}
            {PRESENTERS.map((v) => <option key={v} value={v} disabled={v === "Everyone" && options.hideAttendeeNames}>{t(`meetingOptions.presenters_${v}`)}</option>)}
          </select>
        </label>}
        {options.presenters === "Specific" && <ul aria-label={t("meetingOptions.presenters")}>
          {members.map((i) => (
            <li key={i.userId}><label><input type="checkbox" checked={options.presenterIds.includes(i.userId!)}
              onChange={(e) => set({ presenterIds: e.target.checked ? [...options.presenterIds, i.userId!] : options.presenterIds.filter((x) => x !== i.userId) })} />
              {i.displayName ?? i.userId}</label></li>
          ))}
        </ul>}
        <fieldset disabled={!organizer} className="bc-meeting-coorganizers">
          <legend>{t("meetingOptions.coOrganizers")}</legend>
          {members.length === 0 ? <p>{t("meetingOptions.coOrganizersNone")}</p> : <ul>
            {members.map((i) => (
              <li key={i.userId}><label><input type="checkbox" checked={options.coOrganizerIds.includes(i.userId!)}
                disabled={!options.coOrganizerIds.includes(i.userId!) && options.coOrganizerIds.length >= 10}
                onChange={(e) => set({ coOrganizerIds: e.target.checked ? [...options.coOrganizerIds, i.userId!] : options.coOrganizerIds.filter((x) => x !== i.userId) })} />
                {i.displayName ?? i.userId}</label></li>
            ))}
          </ul>}
        </fieldset>
        {meeting.type === 5 && <label>{t("meetingOptions.production")}
          <select value={options.productionControl ?? "Organizers"}
            onChange={(e) => set({ productionControl: e.target.value as NonNullable<MeetingOptions["productionControl"]> })}>
            {PRODUCTION.map((v) => <option key={v} value={v}>{t(`meetingOptions.production_${v}`)}</option>)}
          </select>
        </label>}
        {/* The attendee chat (T-647), where my events policy lets me turn it on. */}
        {meeting.type === 5 && (townhallChat || options.attendeeChat) && <label className="bc-meeting-switch"><input type="checkbox"
          checked={options.attendeeChat ?? false} disabled={!townhallChat} onChange={(e) => set({ attendeeChat: e.target.checked })} />{t("meetingOptions.attendeeChat")}</label>}
        {meeting.type === 5 && <label>{t("meetingOptions.attendeeView")}
          <select value={options.attendeeView ?? "On"} onChange={(e) => set({ attendeeView: e.target.value as NonNullable<MeetingOptions["attendeeView"]> })}>
            {ATTENDEE_VIEW.map((v) => <option key={v} value={v}>{t(`meetingOptions.attendeeView_${v}`)}</option>)}
          </select>
        </label>}
        {/* A town hall is shown to the organisation only where the organisation may come in (T-1042). */}
        {(meeting.type === 4 || meeting.type === 5) && <label className="bc-meeting-switch"><input type="checkbox" checked={options.discoverable ?? meeting.type === 4}
          disabled={meeting.type === 5 && !options.discoverable && options.lobbyBypass !== "Organization" && options.lobbyBypass !== "Everyone"}
          onChange={(e) => set({ discoverable: e.target.checked })} />{t("townHall.discoverable")}</label>}
        {meeting.type === 5 && options.productionControl === "Specific" && <ul aria-label={t("meetingOptions.production")}>
          {[...new Set([...options.presenterIds, ...members.map((i) => i.userId!)])].map((id) => {
            const producers = options.producerIds ?? [];
            return <li key={id}><label><input type="checkbox" checked={producers.includes(id)}
              disabled={!producers.includes(id) && producers.length >= 10}
              onChange={(e) => set({ producerIds: e.target.checked ? [...producers, id] : producers.filter((x) => x !== id) })} />
              {members.find((i) => i.userId === id)?.displayName ?? id}</label></li>;
          })}
        </ul>}
        {!hidden.has("chat") && <label>{t("meetingOptions.chat")}
          <select value={options.chat} disabled={locked.has("chat")} onChange={(e) => set({ chat: e.target.value as MeetingOptions["chat"] })}>
            {CHAT.map((v) => <option key={v} value={v}>{t(`meetingOptions.chat_${v}`)}</option>)}
          </select>
        </label>}
        {!hidden.has("recorders") && <label>{t("meetingOptions.recorders")}
          <select value={options.recorders ?? "OrganizersAndPresenters"} disabled={locked.has("recorders")} onChange={(e) => set({ recorders: e.target.value as NonNullable<MeetingOptions["recorders"]> })}>
            {RECORDERS.map((v) => <option key={v} value={v}>{t(`meetingOptions.recorders_${v}`)}</option>)}
          </select>
        </label>}
        <label>{t("meetingOptions.recordingAccess")}
          <select value={options.recordingAccess ?? "Everyone"} onChange={(e) => set({ recordingAccess: e.target.value as NonNullable<MeetingOptions["recordingAccess"]> })}>
            {RECORDING_ACCESS.map((v) => <option key={v} value={v}>{t(`meetingOptions.recordingAccess_${v}`)}</option>)}
          </select>
        </label>
        {options.recordingAccess === "Specific" && <ul aria-label={t("meetingOptions.recordingAccess")}>
          {members.map((i) => {
            const viewers = options.recordingViewerIds ?? [];
            return <li key={i.userId}><label><input type="checkbox" checked={viewers.includes(i.userId!)}
              onChange={(e) => set({ recordingViewerIds: e.target.checked ? [...viewers, i.userId!] : viewers.filter((x) => x !== i.userId) })} />
              {i.displayName ?? i.userId}</label></li>;
          })}
        </ul>}
        {SWITCHES.filter((key) => !hidden.has(key)).map((key) => (
          <label key={key} className="bc-meeting-switch"><input type="checkbox" checked={options[key] ?? (key === "allowInviteForwarding" || key === "allowTimeProposals" || key === "raiseHands" || key === "simultaneousSharing")}
            // Once saved on, attendee names stay hidden (T-507); not with everyone presenting.
            disabled={locked.has(key) || (key === "hideAttendeeNames" && (loaded.data?.hideAttendeeNames === true || options.presenters === "Everyone"))}
            onChange={(e) => set({ [key]: e.target.checked })} />{t(`meetingOptions.${key}`)}</label>
        ))}
        {options.hideAttendeeNames && <p className="bc-meeting-note">{t("meetingOptions.hideAttendeeNamesNote")}</p>}
        {options.preventScreenCapture && <p className="bc-meeting-note">{t("meetingOptions.preventScreenCaptureNote")}</p>}
        {options.endToEndEncryption && <p className="bc-meeting-note">{t("meetingOptions.endToEndEncryptionNote")}</p>}
        {!noCart && <CartCaptionsOption meetingId={meeting.id} on={options.cartCaptions === true} saved={loaded.data?.cartCaptions === true}
          onChange={(on) => set({ cartCaptions: on })} />}
        {options.preventCopying && <p className="bc-meeting-note">{t("meetingOptions.preventCopyingNote")}</p>}
        {(options.watermarkSharedContent || options.watermarkVideo) && <p className="bc-meeting-note">{t("meetingOptions.watermarkNote")}</p>}
        {/* "Enable Green room" (T-600): a scheduled meeting, with specific presenters or only organisers. */}
        {meeting.type === 0 && <label className="bc-meeting-switch"><input type="checkbox" checked={options.greenRoom ?? false}
          disabled={!options.greenRoom && (options.presenters === "Everyone" || options.presenters === "Organization")}
          onChange={(e) => set({ greenRoom: e.target.checked })} />{t("meetingOptions.greenRoom")}</label>}
        {meeting.type === 0 && <p className="bc-meeting-note">{t("meetingOptions.greenRoomNote")}</p>}
        {/* "Manage what attendees see" (T-601): a scheduled meeting with specific presenters; attendees lose mic and camera. */}
        {meeting.type === 0 && <label className="bc-meeting-switch"><input type="checkbox" checked={options.manageAttendeeView ?? false}
          disabled={!options.manageAttendeeView && options.presenters !== "Specific"}
          onChange={(e) => set(e.target.checked ? { manageAttendeeView: true, attendeeMic: false, attendeeCamera: false } : { manageAttendeeView: false })} />
          {t("meetingOptions.manageAttendeeView")}</label>}
        {options.manageAttendeeView && <p className="bc-meeting-note">{t("meetingOptions.manageAttendeeViewNote")}</p>}
        <ThemeOptions options={options} set={set} />
        {!noInterpretation && <InterpretationOptions options={options} set={set} members={members.filter((i) => i.userId !== meeting.organizerId
          && !(options.coOrganizerIds ?? []).includes(i.userId!)).map((i) => ({ userId: i.userId!, name: i.displayName ?? i.userId! }))} />}
        {!hidden.has("attendanceReport") && <label className="bc-meeting-switch"><input type="checkbox" checked={options.attendanceReport ?? true}
          disabled={locked.has("attendanceReport")} onChange={(e) => set({ attendanceReport: e.target.checked })} />{t("meetingOptions.attendanceReport")}</label>}
      </fieldset>}
      {canEdit && <PollDrafts meetingId={meeting.id} mode="prepare" />}
      {error && <p role="alert">{error}</p>}
      <div className="bc-meeting-actions">
        <button type="button" onClick={onClose}>{canEdit ? t("meeting.cancelEdit") : t("meeting.done")}</button>
        {canEdit && <button type="button" className="bc-primary" disabled={!options} onClick={() => void save()}>{t("meetingOptions.save")}</button>}
      </div>
      {/* "Select Save as template" (T-753): these options as a template of my own. */}
      {organizer && options && <SaveAsTemplate options={options} />}
    </div>
  );
}

/**
 * "Meeting theme" and "Applied meeting theme" (T-606; Microsoft Support "Use meeting themes in Microsoft Teams", read 2026-12-15): shown
 * only when the organisation has themes; on by default with its first theme.
 */
function ThemeOptions({ options, set }: { options: MeetingOptions; set: (change: Partial<MeetingOptions>) => void }) {
  const { t } = useTranslation();
  const themes = useQuery({ queryKey: ["meeting-themes"], queryFn: meetingThemesApi.list });
  const list = themes.data ?? [];
  const first = list[0];
  if (!first) return null;
  const on = options.theme ?? true;
  const applied = list.some((theme) => theme.id === options.themeId) ? options.themeId! : first.id;
  return <>
    <label className="bc-meeting-switch"><input type="checkbox" checked={on} onChange={(e) => set({ theme: e.target.checked })} />{t("meetingOptions.theme")}</label>
    {on && <label>{t("meetingOptions.appliedTheme")}
      <select value={applied} onChange={(e) => set({ themeId: e.target.value === first.id ? null : e.target.value })}>
        {list.map((theme) => <option key={theme.id} value={theme.id}>{theme.name}</option>)}
      </select></label>}
  </>;
}

/**
 * "Enable language interpretation" (T-597; Microsoft Support "Use language interpretation in Microsoft Teams meetings", read 2026-12-15):
 * interpreters are picked among the invitees (not the organiser or co-organisers), each with "Language" from and into.
 */
function InterpretationOptions({ options, set, members }: { options: MeetingOptions; set: (change: Partial<MeetingOptions>) => void;
  members: { userId: string; name: string }[] }) {
  const { t, i18n } = useTranslation();
  const rows = options.interpreters ?? [];
  const change = (index: number, row: Partial<NonNullable<MeetingOptions["interpreters"]>[number]>) =>
    set({ interpreters: rows.map((r, i) => (i === index ? { ...r, ...row } : r)) });
  const languages = INTERPRETATION_LANGUAGES.map((tag) => <option key={tag} value={tag}>{languageName(tag, i18n?.language ?? "en")}</option>);
  return <>
    <label className="bc-meeting-switch"><input type="checkbox" checked={options.interpretation ?? false}
      onChange={(e) => set({ interpretation: e.target.checked })} />{t("meetingOptions.interpretation")}</label>
    {options.interpretation && <fieldset className="bc-meeting-interpreters"><legend>{t("meetingOptions.interpreters")}</legend>
      {rows.map((row, index) => <div key={index} className="bc-meeting-interpreter">
        <select aria-label={t("meetingOptions.interpreter")} value={row.userId} onChange={(e) => change(index, { userId: e.target.value })}>
          <option value="" disabled>{t("meetingOptions.interpreterPick")}</option>
          {members.map((m) => <option key={m.userId} value={m.userId}>{m.name}</option>)}
        </select>
        <select aria-label={t("meetingOptions.interpretFrom")} value={row.from} onChange={(e) => change(index, { from: e.target.value })}>{languages}</select>
        <select aria-label={t("meetingOptions.interpretTo")} value={row.to} onChange={(e) => change(index, { to: e.target.value })}>{languages}</select>
        <button type="button" onClick={() => set({ interpreters: rows.filter((_, i) => i !== index) })}>{t("meetingOptions.interpreterRemove")}</button>
      </div>)}
      {members.length > 0 && <button type="button" onClick={() => set({ interpreters: [...rows, { userId: members[0]!.userId, from: "en", to: "vi" }] })}>
        {t("meetingOptions.interpreterAdd")}</button>}
      {members.length === 0 && <p className="bc-meeting-note">{t("meetingOptions.interpreterNone")}</p>}
    </fieldset>}
  </>;
}

/**
 * Accessibility > "Provide CART captions" (T-793; Microsoft Support "Use CART captions in a Microsoft Teams meeting (human generated
 * captions)", read 2026-12-20): turned on and saved, "select Copy link" and "send it to the CART captioner".
 */
function CartCaptionsOption({ meetingId, on, saved, onChange }: { meetingId: string; on: boolean; saved: boolean; onChange: (on: boolean) => void }) {
  const { t } = useTranslation();
  const [copied, setCopied] = useState(false);
  const copy = async () => {
    const link = await meetingsApi.cartLink(meetingId).catch(() => null);
    if (!link) return;
    await navigator.clipboard?.writeText(link).catch(() => undefined);
    setCopied(true);
  };
  return <>
    <label className="bc-meeting-switch"><input type="checkbox" checked={on} onChange={(e) => { setCopied(false); onChange(e.target.checked); }} />
      {t("meetingOptions.cartCaptions")}</label>
    {on && <p className="bc-meeting-note">{t("meetingOptions.cartNote")}</p>}
    {on && saved && <button type="button" onClick={() => void copy()}>{t("meetingOptions.cartCopyLink")}</button>}
    {copied && <p className="bc-meeting-note" role="status">{t("meetingOptions.cartCopied")}</p>}
  </>;
}
