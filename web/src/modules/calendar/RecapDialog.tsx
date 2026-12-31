import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { dateFormat } from "../../format";
import { PersonFace } from "../../presence/PersonPhoto";
import { useNavigate } from "react-router-dom";
import { ApiError } from "../../api/errors";
import { meetingsApi, type Meeting } from "../../api/meetings";
import { townHallsApi } from "../../api/townhalls";
import { SafeHtml } from "../chat/SafeHtml";
import { AttachmentList } from "../chat/Attachments";
import { api } from "../../api/client";
import { callDuration } from "../../media/duration";
import { popOutRecap } from "../../layout/popOut";
import type { Person } from "../../api/types";
import { PeoplePicker } from "../chat/ChatPeople";
import { SharedWith } from "../chat/SharedWith";
import "./CalendarWorkspace.css";

const searchPeople = (query: string) => api.people(query);

/**
 * After a meeting (T-177): each time it met and how many came, its chat, notes, Q&A and polls in one place; attendance for
 * those who run it, and its recordings (T-174) to watch.
 */
export function RecapDialog({ meeting, onAttendance, onClose, inPage = false }: {
  meeting: Meeting; onAttendance: () => void; onClose: () => void;
  /** On a page of its own (T-879), not over the calendar. */
  inPage?: boolean;
}) {
  const { t, i18n } = useTranslation();
  const navigate = useNavigate();
  // "Select Load more meetings" when the occurrence isn't listed (T-880): 50 more each time.
  const [roomCount, setRoomCount] = useState(50);
  const recap = useQuery({ queryKey: ["meeting-recap", meeting.id, roomCount], queryFn: () => meetingsApi.recap(meeting.id, roomCount === 50 ? undefined : roomCount),
    placeholderData: (previous) => previous });
  const when = dateFormat(i18n.language, { dateStyle: "medium", timeStyle: "short" });
  const r = recap.data;
  // "the event recording, transcript, shared files, notes" (T-728; Microsoft Support "Recap in Microsoft Teams", read 2026-12-16): the files
  // shared in the meeting's chat that I may read; none when I am not in its chat.
  const files = useQuery({ queryKey: ["meeting-recap-files", meeting.conversationId], queryFn: () => api.chatFiles(meeting.conversationId, false),
    retry: false });
  const queryClient = useQueryClient();
  // A town hall's organiser publishes a recording to the people it was open to, or takes it back (T-1044).
  const [publishFailed, setPublishFailed] = useState<string | null>(null);
  const publish = async (recordingId: string | null) => {
    if (recordingId && !window.confirm(t("recap.publishConfirm"))) return;
    setPublishFailed(null);
    try {
      await townHallsApi.publishRecording(meeting.id, recordingId);
      await queryClient.invalidateQueries({ queryKey: ["meeting-recap", meeting.id] });
    } catch (e) {
      setPublishFailed(e instanceof ApiError && e.title ? e.title : t("error.generic"));
    }
  };
  const [more, setMore] = useState(false);
  const [deleteFailed, setDeleteFailed] = useState(false);
  // T-878 (Microsoft Support "Recap in Microsoft Teams", read 2026-12-21): "Share the link to a recap with anyone in your org for easier
  // reference to past content." The link opens this recap from the calendar; the meeting's own access rules still decide who sees it.
  const [linkState, setLinkState] = useState<"copied" | "failed" | null>(null);
  // "select Share. Add recipients names … The specified people will have recap access when you share." (T-881)
  const [sharing, setSharing] = useState(false);
  const [shareWith, setShareWith] = useState<Person[]>([]);
  const [shareState, setShareState] = useState<{ ok: boolean; count: number } | null>(null);
  // Those who asked for the recap (T-882): its organisers answer here; for anyone else the list is refused and nothing shows.
  const requests = useQuery({ queryKey: ["recap-access-requests", meeting.id], queryFn: () => meetingsApi.recapAccessRequests(meeting.id), retry: false });
  const answer = async (userId: string, approve: boolean) => {
    try {
      await meetingsApi.answerRecapAccess(meeting.id, userId, approve);
    } finally {
      await queryClient.invalidateQueries({ queryKey: ["recap-access-requests", meeting.id] });
    }
  };
  const share = async () => {
    try {
      const added = await meetingsApi.shareRecap(meeting.id, shareWith.map((p) => p.userId));
      setShareState({ ok: true, count: added });
      setShareWith([]);
      setSharing(false);
    } catch {
      setShareState({ ok: false, count: 0 });
    }
  };
  const copyLink = async () => {
    try {
      await navigator.clipboard.writeText(`${window.location.origin}/calendar?recap=${encodeURIComponent(meeting.id)}`);
      setLinkState("copied");
    } catch {
      setLinkState("failed");
    }
  };
  // T-877 (Microsoft Support "Recap in Microsoft Teams", read 2026-12-21): "In recurring events, easily view recaps from any occurrence.
  // Open the recap and select an occurrence from the dropdown menu." One session narrows the sessions and recordings to it; the chat,
  // files, notes, Q&A and polls belong to the whole meeting and stay.
  const [session, setSession] = useState<string>("all");
  const rooms = r ? (session === "all" ? r.rooms : r.rooms.filter((room) => room.callId === session)) : [];
  const recordings = (r?.recordings ?? []).filter((rec) => session === "all" || rec.callId === session);
  // "More options > Delete recap content" (T-340): everything at once, for good; the chat and shared files stay.
  const deleteContent = async () => {
    setMore(false);
    if (!window.confirm(t("recap.deleteConfirm"))) return;
    setDeleteFailed(false);
    try {
      await meetingsApi.deleteRecap(meeting.id);
      await queryClient.invalidateQueries({ queryKey: ["meeting-recap", meeting.id] });
    } catch {
      setDeleteFailed(true);
    }
  };
  return (
    <div className={inPage ? "bc-recap bc-recap-page" : "bc-meeting-dialog bc-recap"} role={inPage ? "region" : "dialog"}
      aria-label={t("recap.title", { title: meeting.title })}>
      <h2>{t("recap.title", { title: meeting.title })}</h2>
      {r?.canSeeAttendance && <div className="bc-recap-more">
        <button type="button" aria-haspopup="menu" aria-expanded={more} onClick={() => setMore((open) => !open)}>{t("recap.moreOptions")}</button>
        {more && <div role="menu"><button type="button" role="menuitem" onClick={() => void deleteContent()}>{t("recap.deleteContent")}</button></div>}
      </div>}
      <button type="button" aria-expanded={sharing} onClick={() => { setSharing((open) => !open); setShareState(null); }}>{t("recap.share")}</button>
      <button type="button" className="bc-recap-copy" onClick={() => void copyLink()}>{t("recap.copyLink")}</button>
      {sharing && <div className="bc-recap-share" role="group" aria-label={t("recap.share")}>
        <PeoplePicker search={searchPeople} chosen={shareWith} onChange={setShareWith} />
        <button type="button" className="bc-primary" disabled={shareWith.length === 0} onClick={() => void share()}>{t("recap.shareSend")}</button>
        <SharedWith queryKey={["recap-shares", meeting.id]} load={() => meetingsApi.recapShares(meeting.id)} remove={(userId) => meetingsApi.stopSharingRecap(meeting.id, userId)} />
      </div>}
      {(requests.data?.length ?? 0) > 0 && <section aria-label={t("recap.accessRequests")}>
        <h3>{t("recap.accessRequests")}</h3>
        <ul>{requests.data!.map((r) => <li key={r.userId}><PersonFace userId={r.userId} name={r.displayName} />{r.displayName}{" "}
          <button type="button" onClick={() => void answer(r.userId, true)}>{t("recap.approveAccess", { name: r.displayName })}</button>
          <button type="button" onClick={() => void answer(r.userId, false)}>{t("recap.declineAccess", { name: r.displayName })}</button></li>)}</ul>
      </section>}
      {shareState && <p role="status">{shareState.ok ? t("recap.shared", { count: shareState.count }) : t("recap.shareFailed")}</p>}
      {/* "Open meeting recap in new window" (T-879; Microsoft Support "Recap in Microsoft Teams", read 2026-12-21). */}
      {!inPage && <button type="button" onClick={() => { popOutRecap(meeting.id); onClose(); }}>{t("recap.popOut")}</button>}
      {linkState && <p role="status">{t(linkState === "copied" ? "recap.linkCopied" : "recap.linkFailed")}</p>}
      {deleteFailed && <p role="alert">{t("recap.deleteFailed")}</p>}
      {r && <>
        <section aria-label={t("recap.sessions")}>
          <h3>{t("recap.sessions")}</h3>
          {r.rooms.length > 1 && <label className="bc-recap-occurrence">{t("recap.occurrence")}
            <select value={session} onChange={(e) => setSession(e.target.value)}>
              <option value="all">{t("recap.allOccurrences", { count: r.rooms.length })}</option>
              {r.rooms.map((room) => <option key={room.callId} value={room.callId}>{when.format(new Date(room.startedAt))}</option>)}
            </select></label>}
          {r.moreRooms && <button type="button" onClick={() => setRoomCount((n) => n + 50)}>{t("recap.loadMore")}</button>}
          {rooms.length === 0 ? <p>{t("recap.notMet")}</p> : <ul>
            {rooms.map((room) => <li key={room.callId}>{when.format(new Date(room.startedAt))} · {t("attendance.people", { count: room.people })}</li>)}
          </ul>}
          {r.canSeeAttendance && r.rooms.length > 0 && <button type="button" onClick={onAttendance}>{t("attendance.open")}</button>}
        </section>
        {(r.recordings?.length ?? 0) > 0 && <section aria-label={t("recap.recordings")}>
          <h3>{t("recap.recordings")}</h3>
          {recordings.length === 0 && <p>{t("recap.noRecordingsThen")}</p>}
          <ul>{recordings.map((rec) => <li key={rec.id}>{when.format(new Date(rec.startedAt))} · {callDuration(Math.round(rec.durationMs / 1000))}
            {" "}{rec.status === 2 ? <button type="button" onClick={() => navigate(`/recordings/${rec.id}`)}>{t("recording.watch")}</button>
              : <span>{t(rec.status === 6 ? "recap.recordingInBin" : rec.status === 5 ? "recap.recordingDeleted" : rec.status === 4 ? "recap.recordingExpired" : rec.status === 3 ? "recap.recordingFailed" : "recap.recordingPreparing")}</span>}
            {r.publishedRecordingId === rec.id && <span> · {t("recap.published")}</span>}
            {r.publishesRecording && rec.status === 2 && <button type="button" onClick={() => void publish(r.publishedRecordingId === rec.id ? null : rec.id)}>
              {t(r.publishedRecordingId === rec.id ? "recap.unpublish" : "recap.publish")}</button>}</li>)}</ul>
          {publishFailed && <p role="alert">{publishFailed}</p>}
        </section>}
        <section aria-label={t("recap.chat")}>
          <h3>{t("recap.chat")}</h3>
          <p>{t("recap.messages", { count: r.chatMessages })} <button type="button" onClick={() => navigate(`/chat?c=${r.conversationId}`)}>{t("meeting.openChat")}</button></p>
        </section>
        {(files.data?.length ?? 0) > 0 && <section aria-label={t("recap.files")}>
          <h3>{t("recap.files")}</h3>
          <AttachmentList attachments={files.data!} />
        </section>}
        <section aria-label={t("meetingNotes.title")}>
          <h3>{t("meetingNotes.title")}</h3>
          {r.notes && r.notes.text.trim() ? <SafeHtml className="bc-recap-notes bc-message-body" checklist={{}} html={r.notes.html} /> : <p>{t("recap.noNotes")}</p>}
        </section>
        <section aria-label={t("qa.title")}>
          <h3>{t("qa.title")}</h3>
          <p>{t("recap.questions", { count: r.questions, answered: r.answeredQuestions })}</p>
        </section>
        {r.polls.length > 0 && <section aria-label={t("recap.polls")}>
          <h3>{t("recap.polls")}</h3>
          <ul>{r.polls.map((p) => <li key={p.id}>{p.question}{p.closed && <> · {t("poll.closed")}</>}</li>)}</ul>
        </section>}
      </>}
      <div className="bc-meeting-actions">
        <button type="button" className="bc-primary" onClick={onClose}>{t("call.dismiss")}</button>
      </div>
    </div>
  );
}
