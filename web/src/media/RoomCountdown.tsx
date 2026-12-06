import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";

/** "12:05" for 725 seconds, "1:02:03" past an hour. */
export function countdownText(seconds: number): string {
  const s = Math.max(0, Math.ceil(seconds));
  const h = Math.floor(s / 3600);
  const m = Math.floor((s % 3600) / 60);
  const rest = String(s % 60).padStart(2, "0");
  return h > 0 ? `${h}:${String(m).padStart(2, "0")}:${rest}` : `${m}:${rest}`;
}

/** The time left in the breakout room I am in, when the organiser set a timer (T-169). */
export function RoomCountdown({ closesAt }: { closesAt: string }) {
  const { t } = useTranslation();
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(timer);
  }, []);
  const left = (new Date(closesAt).getTime() - now) / 1000;
  // A timer region is not announced on every tick (its live setting is off); people read it when they look.
  return <div className={`bc-room-countdown${left <= 60 ? " is-ending" : ""}`} role="timer" aria-label={t("breakout.timeLeft")}>
    {t("breakout.closesIn", { time: countdownText(left) })}
  </div>;
}
