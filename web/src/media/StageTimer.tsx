import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { callsApi, type CallTimer } from "../api/calls";

/** Seconds left on a stage timer at <paramref name="now"/>: counts down while running, stays while paused. */
export function timerLeft(timer: CallTimer, now = Date.now()): number {
  if (timer.endsAt) return Math.max(0, Math.ceil((Date.parse(timer.endsAt) - now) / 1000));
  return timer.remainingSeconds ?? timer.seconds;
}

export function timerText(seconds: number): string {
  const h = Math.floor(seconds / 3600), m = Math.floor((seconds % 3600) / 60), s = seconds % 60;
  const two = (n: number) => String(n).padStart(2, "0");
  return h > 0 ? `${h}:${two(m)}:${two(s)}` : `${two(m)}:${two(s)}`;
}

/**
 * The timer on the meeting stage (T-746; Microsoft Support "Facilitator in Microsoft Teams meetings", read 2026-12-20: a timer "on the
 * meeting stage"). Everyone sees it count down; the meeting's organisers and presenters start, pause, resume, reset and stop it.
 */
export function StageTimer({ callId, timer, canSet, open }: { callId: string; timer: CallTimer | null | undefined; canSet: boolean; open: boolean }) {
  const { t } = useTranslation();
  const [now, setNow] = useState(() => Date.now());
  const [minutes, setMinutes] = useState("5");
  const [failed, setFailed] = useState(false);
  const running = Boolean(timer?.endsAt);
  useEffect(() => {
    if (!running) return;
    const tick = window.setInterval(() => setNow(Date.now()), 500);
    return () => window.clearInterval(tick);
  }, [running]);
  const act = (action: number, seconds?: number) => {
    setFailed(false);
    void callsApi.setTimer(callId, action, seconds).catch(() => setFailed(true));
  };
  const left = timer ? timerLeft(timer, now) : 0;
  return <>
    {timer && <p className={`bc-call-timer${left === 0 ? " bc-call-timer-over" : ""}`} role="timer" aria-label={t("call.timer.label")}>
      {left === 0 ? t("call.timer.over") : timerText(left)}{!running && left > 0 && <small> {t("call.timer.paused")}</small>}</p>}
    {canSet && open && <div className="bc-call-timer-panel" role="group" aria-label={t("call.timer.title")}>
      <label>{t("call.timer.minutes")} <input type="number" min={1} max={240} value={minutes} onChange={(event) => setMinutes(event.target.value)} /></label>
      <button type="button" onClick={() => { const value = Math.round(Number(minutes) * 60); if (value >= 10) act(0, Math.min(value, 4 * 3600)); }}>
        {t("call.timer.start")}</button>
      {timer && running && <button type="button" onClick={() => act(1)}>{t("call.timer.pause")}</button>}
      {timer && !running && left > 0 && <button type="button" onClick={() => act(2)}>{t("call.timer.resume")}</button>}
      {timer && <button type="button" onClick={() => act(3)}>{t("call.timer.reset")}</button>}
      {timer && <button type="button" onClick={() => act(4)}>{t("call.timer.stop")}</button>}
      {failed && <p role="alert">{t("call.timer.failed")}</p>}
    </div>}
  </>;
}
