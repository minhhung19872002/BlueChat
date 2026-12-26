import { useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router-dom";
import { ApiError } from "../../api/errors";
import { meetingsApi } from "../../api/meetings";
import "./CalendarWorkspace.css";

/** The meeting ID in what was typed or pasted: twelve digits, spaced or not, alone, in a link or in a line of the invitation; null without one. */
export function meetingIdIn(text: string): string | null {
  return /(?<!\d)\d(?:[\s-]?\d){11}(?![\s-]?\d)/.exec(text)?.[0].replace(/\D/g, "") ?? null;
}

/**
 * "Join with an ID" (T-999; Microsoft Support "Join a meeting in Microsoft Teams", read 2026-12-26: "Select the dropdown arrow next to Meet now
 * and select Join with an ID", "Enter a meeting ID and passcode."): the ID, or the whole link, and the passcode; then the ordinary join page.
 * A wrong ID and a wrong passcode read the same, so nobody learns here which IDs exist.
 */
export function JoinByIdDialog({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [typed, setTyped] = useState("");
  const [passcode, setPasscode] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const checking = useRef(false);
  const go = async () => {
    if (checking.current) return;
    const id = meetingIdIn(typed);
    if (!id) { setError(t("meeting.idIncomplete")); return; }
    checking.current = true;
    setBusy(true);
    setError(null);
    try {
      await meetingsApi.checkCode(id, passcode.trim() || null);
      onClose();
      navigate(`/meet/${id}`, { state: { passcode: passcode.trim() } });
    } catch (failure) {
      setError(failure instanceof ApiError && failure.status !== 404 ? failure.title : t(failure instanceof ApiError ? "meeting.idOrPasscodeWrong" : "meeting.joinFailed"));
      setBusy(false);
      checking.current = false;
    }
  };
  return <form className="bc-meeting-dialog" role="dialog" aria-label={t("meeting.joinById")} onSubmit={(event) => { event.preventDefault(); void go(); }}
    onKeyDown={(event) => { if (event.key === "Escape") { event.stopPropagation(); onClose(); } }}>
    <h2>{t("meeting.joinById")}</h2>
    <label>{t("meeting.idOrLink")}<input value={typed} maxLength={2000} autoFocus autoComplete="off" onChange={(e) => setTyped(e.target.value)} /></label>
    <label>{t("meeting.passcode")}<input value={passcode} maxLength={32} autoComplete="off" autoCapitalize="none" spellCheck={false} onChange={(e) => setPasscode(e.target.value)} /></label>
    <p className="bc-meeting-hint">{t("meeting.joinByIdHint")}</p>
    {error && <p className="bc-meeting-problem" role="alert">{error}</p>}
    <div className="bc-meeting-actions">
      <button type="button" onClick={onClose}>{t("meeting.cancelEdit")}</button>
      <button type="submit" className="bc-primary" disabled={busy || !typed.trim()}>{t("meeting.joinByIdGo")}</button>
    </div>
  </form>;
}
