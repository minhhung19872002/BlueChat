import { VideoCameraOutlined } from "@ant-design/icons";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { useParams } from "react-router-dom";
import { meetingsApi } from "../../api/meetings";
import { useCalls } from "../../media/CallProvider";
import "./CalendarWorkspace.css";

/**
 * A meeting opened from its link or code (/meet/<code>, T-147): what it is, the passcode when someone not invited joins,
 * and Join — the meeting's call, in its chat, with or without video.
 */
export default function MeetPage() {
  const { t, i18n } = useTranslation();
  const { code = "" } = useParams();
  const calls = useCalls();
  const lobby = useQuery({ queryKey: ["meeting-code", code], queryFn: () => meetingsApi.byCode(code), retry: false });
  const [passcode, setPasscode] = useState("");
  const [error, setError] = useState<string | null>(null);

  const join = async (video: boolean) => {
    setError(null);
    try {
      const meeting = await meetingsApi.join(code, lobby.data?.needsPasscode ? passcode.trim() : null);
      await calls.start(meeting.conversationId, video);
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : t("meeting.joinFailed"));
    }
  };

  if (lobby.isError) {
    return <section className="bc-meet"><h1>{t("meeting.unknownCode")}</h1></section>;
  }

  const m = lobby.data;
  const when = m && new Intl.DateTimeFormat(i18n.language, { dateStyle: "full", timeStyle: "short" }).format(new Date(m.startAt));
  return (
    <section className="bc-meet" aria-label={m?.title ?? t("meeting.join")}>
      {m && <>
        <h1>{m.title}</h1>
        <p>{when}</p>
        <p>{t("meeting.organizedBy", { name: m.organizerName })}</p>
        {m.cancelled ? <p role="alert">{t("meeting.cancelled")}</p> : <>
          {m.needsPasscode && <label>{t("meeting.passcode")}<input value={passcode} maxLength={32} autoComplete="off" onChange={(e) => setPasscode(e.target.value)} /></label>}
          <div className="bc-meeting-actions">
            <button type="button" disabled={calls.inCall || (m.needsPasscode && !passcode.trim())} onClick={() => void join(false)}>{t("meeting.joinAudio")}</button>
            <button type="button" className="bc-primary" disabled={calls.inCall || (m.needsPasscode && !passcode.trim())} onClick={() => void join(true)}>
              <VideoCameraOutlined aria-hidden="true" /> {t("meeting.join")}
            </button>
          </div>
        </>}
        {error && <p role="alert">{error}</p>}
      </>}
    </section>
  );
}
