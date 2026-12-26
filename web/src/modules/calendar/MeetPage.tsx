import { datesText } from "./wholeDays";
import { VideoCameraOutlined } from "@ant-design/icons";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { useLocation, useParams } from "react-router-dom";
import { dateFormat } from "../../format";
import { meetingsApi } from "../../api/meetings";
import { ApiError } from "../../api/errors";
import { useCalls } from "../../media/CallProvider";
import { useMeetingSecret } from "./meetingSecret";
import "./CalendarWorkspace.css";

/**
 * A meeting opened from its link or code (/meet/<code>, T-147): what it is, the passcode when someone not invited joins
 * by the ID alone (a shared link carries a secret instead, T-1000), and Join — the screen before joining, then the meeting's call in its chat.
 */
export default function MeetPage() {
  const { t, i18n } = useTranslation();
  const { code = "" } = useParams();
  const calls = useCalls();
  const lobby = useQuery({ queryKey: ["meeting-code", code], queryFn: () => meetingsApi.byCode(code), retry: false });
  const [secret, forget] = useMeetingSecret(code);
  // Coming from "Join with an ID" (T-999) the passcode has been given already.
  const given: unknown = (useLocation().state as { passcode?: unknown } | null)?.passcode;
  const [passcode, setPasscode] = useState(typeof given === "string" ? given : "");
  const [error, setError] = useState<string | null>(null);

  const byLink = !!lobby.data?.needsPasscode && secret !== null;
  const asksPasscode = !!lobby.data?.needsPasscode && !byLink;

  const join = async () => {
    setError(null);
    try {
      const meeting = await (byLink ? meetingsApi.join(code, null, secret) : meetingsApi.join(code, lobby.data?.needsPasscode ? passcode.trim() : null));
      if (byLink) { forget(); void lobby.refetch(); } // in the meeting's chat from now on: nothing is asked again
      // Then the screen before joining (T-150): devices, preview, camera and mic on or off.
      calls.prepare(meeting.conversationId, meeting.title);
    } catch (failure) {
      // The organiser renewed the link since: the passcode is left.
      if (byLink && failure instanceof ApiError && failure.code === "meeting_passcode_wrong") { forget(); setError(t("meeting.linkEnded")); return; }
      setError(failure instanceof Error ? failure.message : t("meeting.joinFailed"));
    }
  };

  if (lobby.isError) {
    return <section className="bc-meet"><h1>{t("meeting.unknownCode")}</h1>{secret && <p>{t("meeting.linkEndedAsk")}</p>}</section>;
  }

  const m = lobby.data;
  const when = m && (m.allDay ? datesText(m, m.timeZone, i18n.language, { weekday: "long", day: "numeric", month: "long", year: "numeric" }) : dateFormat(i18n.language, { dateStyle: "full", timeStyle: "short" }).format(new Date(m.startAt)));
  return (
    <section className="bc-meet" aria-label={m?.title ?? t("meeting.join")}>
      {m && <>
        <h1>{m.title}</h1>
        <p>{when}</p>
        <p>{t("meeting.organizedBy", { name: m.organizerName })}</p>
        {/* "Show meeting info on join screen" (T-604): who is in before I join. */}
        {typeof m.peopleIn === "number" && <p className="bc-meet-info" role="status">
          {t("meeting.peopleIn", { count: m.peopleIn })} · {t(m.organizerIn ? "meeting.organizerIn" : "meeting.organizerNotIn")}</p>}
        {m.cancelled || m.expired ? <p role="alert">{t(m.cancelled ? "meeting.cancelled" : "meeting.expired")}</p> : <>
          {asksPasscode && <label>{t("meeting.passcode")}<input value={passcode} maxLength={32} autoComplete="off" onChange={(e) => setPasscode(e.target.value)} /></label>}
          <div className="bc-meeting-actions">
            <button type="button" className="bc-primary" disabled={asksPasscode && !passcode.trim()} onClick={() => void join()}>
              <VideoCameraOutlined aria-hidden="true" /> {t("meeting.join")}
            </button>
          </div>
        </>}
        {error && <p role="alert">{error}</p>}
      </>}
    </section>
  );
}
