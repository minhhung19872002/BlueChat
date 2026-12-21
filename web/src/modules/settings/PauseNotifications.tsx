import { Button, Form, Select } from "antd";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";

/** How long a pause lasts: minutes, or "tomorrow" (8:00 the next morning, local time). */
export const PAUSE_CHOICES = ["30", "60", "120", "240", "tomorrow"] as const;

export function pauseEnd(choice: (typeof PAUSE_CHOICES)[number], now = new Date()): string {
  if (choice === "tomorrow") {
    const end = new Date(now);
    end.setDate(end.getDate() + 1);
    end.setHours(8, 0, 0, 0);
    return end.toISOString();
  }
  return new Date(now.getTime() + Number(choice) * 60_000).toISOString();
}

/**
 * Pause all notifications for a while (T-850; Microsoft 365 Roadmap 569205: "Users can now temporarily pause all notifications to
 * minimize interruptions", "without changing their existing notification settings"). Calls and meetings still come through, as with
 * "Mute all"; the pause ends by itself or with "Resume".
 */
export function PauseNotifications({ until, onChange }: { until: string | null; onChange: (value: string | null) => void }) {
  const { t, i18n } = useTranslation();
  const [now, setNow] = useState(() => Date.now());
  const end = until ? Date.parse(until) : NaN;
  const paused = end > now;
  useEffect(() => {
    if (!paused) return;
    const timer = window.setTimeout(() => setNow(Date.now()), Math.min(end - now + 50, 2_147_000_000));
    return () => window.clearTimeout(timer);
  }, [paused, end, now]);
  return <Form.Item label={t("settings.pauseAll")} htmlFor="bc-pause-all" extra={t("settings.pauseAllHelp")}>
    {paused
      ? <span className="bc-pause-all" role="status">
        {t("settings.pausedUntil", { time: new Date(end).toLocaleString(i18n.language, { weekday: "short", hour: "2-digit", minute: "2-digit" }) })}{" "}
        <Button size="small" onClick={() => onChange(null)}>{t("settings.resumeNotifications")}</Button>
      </span>
      : <Select id="bc-pause-all" value={null} placeholder={t("settings.pauseFor")} style={{ minWidth: 220 }}
        onChange={(choice: (typeof PAUSE_CHOICES)[number]) => { onChange(pauseEnd(choice)); setNow(Date.now()); }}
        options={PAUSE_CHOICES.map((choice) => ({ value: choice, label: t(`settings.pauseChoices.${choice}`) }))} />}
  </Form.Item>;
}
