import { useQuery } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { meetingsApi, type Meeting, type MeetingOptions } from "../../api/meetings";
import { PollDrafts } from "../chat/PollDrafts";
import "./CalendarWorkspace.css";

const BYPASS = ["Organizers", "Invited", "Organization", "Everyone"] as const;
const ADMITTERS = ["OrganizersAndPresenters", "Organizers"] as const;
const RECORDERS = ["OrganizersAndPresenters", "Organizers", "NoOne"] as const;
const RECORDING_ACCESS = ["Everyone", "Organizers", "Specific"] as const;
const PRESENTERS = ["Organizers", "Specific", "Organization", "Everyone"] as const;
const PRODUCTION = ["Organizers", "Presenters", "Specific"] as const;
const ATTENDEE_VIEW = ["On", "Preview", "Off"] as const;
const CHAT = ["On", "InMeetingOnly", "Off"] as const;
const SWITCHES = ["attendeeMic", "attendeeCamera", "reactions", "qaOff", "qaModerated", "qaPresentersManage", "qaAnonymousPosts", "recordAutomatically", "locked", "hideAttendeeNames", "allowForwarding", "allowInviteForwarding", "preventScreenCapture", "preventCopying", "watermarkSharedContent", "watermarkVideo"] as const;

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
        <label>{t("meetingOptions.lobbyBypass")}
          <select value={options.lobbyBypass} onChange={(e) => set({ lobbyBypass: e.target.value as MeetingOptions["lobbyBypass"] })}>
            {BYPASS.map((v) => <option key={v} value={v}>{t(`meetingOptions.bypass_${v}`)}</option>)}
          </select>
        </label>
        <label>{t("meetingOptions.lobbyAdmitters")}
          <select value={options.lobbyAdmitters ?? "OrganizersAndPresenters"} onChange={(e) => set({ lobbyAdmitters: e.target.value as NonNullable<MeetingOptions["lobbyAdmitters"]> })}>
            {ADMITTERS.map((v) => <option key={v} value={v}>{t(`meetingOptions.admitters_${v}`)}</option>)}
          </select>
        </label>
        <label className="bc-meeting-switch"><input type="checkbox" checked={options.rejectLobby ?? false}
          onChange={(e) => set({ rejectLobby: e.target.checked })} />{t("meetingOptions.rejectLobby")}</label>
        <label>{t("meetingOptions.presenters")}
          <select value={options.presenters} onChange={(e) => set({ presenters: e.target.value as MeetingOptions["presenters"] })}>
            {/* Hidden attendee names need chosen presenters, not everyone (T-507). */}
            {PRESENTERS.map((v) => <option key={v} value={v} disabled={v === "Everyone" && options.hideAttendeeNames}>{t(`meetingOptions.presenters_${v}`)}</option>)}
          </select>
        </label>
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
        {meeting.type === 5 && <label>{t("meetingOptions.attendeeView")}
          <select value={options.attendeeView ?? "On"} onChange={(e) => set({ attendeeView: e.target.value as NonNullable<MeetingOptions["attendeeView"]> })}>
            {ATTENDEE_VIEW.map((v) => <option key={v} value={v}>{t(`meetingOptions.attendeeView_${v}`)}</option>)}
          </select>
        </label>}
        {meeting.type === 5 && options.productionControl === "Specific" && <ul aria-label={t("meetingOptions.production")}>
          {[...new Set([...options.presenterIds, ...members.map((i) => i.userId!)])].map((id) => {
            const producers = options.producerIds ?? [];
            return <li key={id}><label><input type="checkbox" checked={producers.includes(id)}
              disabled={!producers.includes(id) && producers.length >= 10}
              onChange={(e) => set({ producerIds: e.target.checked ? [...producers, id] : producers.filter((x) => x !== id) })} />
              {members.find((i) => i.userId === id)?.displayName ?? id}</label></li>;
          })}
        </ul>}
        <label>{t("meetingOptions.chat")}
          <select value={options.chat} onChange={(e) => set({ chat: e.target.value as MeetingOptions["chat"] })}>
            {CHAT.map((v) => <option key={v} value={v}>{t(`meetingOptions.chat_${v}`)}</option>)}
          </select>
        </label>
        <label>{t("meetingOptions.recorders")}
          <select value={options.recorders ?? "OrganizersAndPresenters"} onChange={(e) => set({ recorders: e.target.value as NonNullable<MeetingOptions["recorders"]> })}>
            {RECORDERS.map((v) => <option key={v} value={v}>{t(`meetingOptions.recorders_${v}`)}</option>)}
          </select>
        </label>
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
        {SWITCHES.map((key) => (
          <label key={key} className="bc-meeting-switch"><input type="checkbox" checked={options[key] ?? key === "allowInviteForwarding"}
            // Once saved on, attendee names stay hidden (T-507); not with everyone presenting.
            disabled={key === "hideAttendeeNames" && (loaded.data?.hideAttendeeNames === true || options.presenters === "Everyone")}
            onChange={(e) => set({ [key]: e.target.checked })} />{t(`meetingOptions.${key}`)}</label>
        ))}
        {options.hideAttendeeNames && <p className="bc-meeting-note">{t("meetingOptions.hideAttendeeNamesNote")}</p>}
        {options.preventScreenCapture && <p className="bc-meeting-note">{t("meetingOptions.preventScreenCaptureNote")}</p>}
        {options.preventCopying && <p className="bc-meeting-note">{t("meetingOptions.preventCopyingNote")}</p>}
        {(options.watermarkSharedContent || options.watermarkVideo) && <p className="bc-meeting-note">{t("meetingOptions.watermarkNote")}</p>}
        <label className="bc-meeting-switch"><input type="checkbox" checked={options.attendanceReport ?? true}
          onChange={(e) => set({ attendanceReport: e.target.checked })} />{t("meetingOptions.attendanceReport")}</label>
      </fieldset>}
      {canEdit && <PollDrafts meetingId={meeting.id} mode="prepare" />}
      {error && <p role="alert">{error}</p>}
      <div className="bc-meeting-actions">
        <button type="button" onClick={onClose}>{canEdit ? t("meeting.cancelEdit") : t("meeting.done")}</button>
        {canEdit && <button type="button" className="bc-primary" disabled={!options} onClick={() => void save()}>{t("meetingOptions.save")}</button>}
      </div>
    </div>
  );
}
