import { DEFAULT_REMINDER, REMINDERS } from "../../notify/reminderTimes";
import { useQuery } from "@tanstack/react-query";
import { setAvailabilityAlert, useAlertPeople } from "../../notify/AvailabilityAlerts";
import { RINGTONES, startRing, type RingtoneName } from "../../media/ringtone";
import { App as AntApp, Button, Card, Form, Input, notification, Radio, Select, Switch, Typography } from "antd";
import { CHIMES, playChime, SOUND_KINDS, type ChimeName } from "../../notify/chime";
import { useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { ApiError, api } from "../../api/client";
import { fontScales, type FontScale, type UserSettings } from "../../api/types";
import { browserTimeZone, formatDateTime, localeWeekStart, timeZones, weekdayName } from "../../format";
import { DEFAULT_LANGUAGE, supportedLanguages } from "../../i18n";
import { useSession } from "../../store/session";
import { disablePush, enablePush, pushEnabled, pushSupported } from "../../push/webPush";
import { appBar } from "../../layout/apps";
import { MAX_QUICK_REACTIONS, QUICK_REACTIONS } from "../chat/ChatMessageItem";
import { EmojiGlyph } from "../chat/EmojiGlyph";
import { EmojiPicker } from "../chat/EmojiPicker";
import { DeviceSettings } from "./DeviceSettings";
import { SignLanguageCard } from "./SignLanguageCard";
import { MessageShortcutsCard } from "./MessageShortcutsCard";
import { ChannelNotificationsCard } from "./ChannelNotificationsCard";
import { CallHandlingCard } from "./CallHandlingCard";
import { BlockedContacts } from "./BlockedContacts";
import { EfficiencyCard } from "./EfficiencyCard";
import { NamePronunciationCard } from "./NamePronunciationCard";
import { VoicemailGreetingCard } from "./VoicemailGreetingCard";
import { TypedGreetingsCard } from "./TypedGreetingsCard";
import { AnswerRulesCard } from "./AnswerRulesCard";
import { PauseNotifications } from "./PauseNotifications";
import { usePeopleSearch } from "../calls/peopleSearch";
import { filterSettings } from "./settingsSearch";
import { GetDesktopAppCard } from "./GetDesktopAppCard";
import { askStartWithWindowsHost, inDesktopApp, LOCK_OFF_KEY, offWhenLocked, onHost, startWithWindowsHost } from "../../desktop/bridge";
import { channelOpening, setChannelOpening, type ChannelOpening } from "../teams/channelOpening";
import { JOIN_BAR_KEY, joinBarShown } from "../../notify/MeetingJoinBar";
import { outsideOn, outsideSupported, setOutside } from "../../presence/outsideActivity";
import { useWindowsQuiet } from "../../desktop/windowsQuiet";

export const SETTINGS_SECTIONS = ["general", "appearance", "notifications", "calls", "devices", "shortcuts", "privacy"] as const;
type SettingsSection = (typeof SETTINGS_SECTIONS)[number];
/** Asks an open Settings page to look at the address again: `#privacy` opens a part, `#quick-reactions` the part a setting is in. */
export const SETTINGS_OPEN = "bc:settings-open";

/** Closed parts stay in the page (what is being changed there is kept, and the search reads them), out of sight. `open` null: all. */
function Section({ name, open, children }: { name: SettingsSection; open: SettingsSection | null; children: ReactNode }) {
  return <div data-section={name} className={`bc-settings-section${open !== null && open !== name ? " is-closed" : ""}`}>{children}</div>;
}

/**
 * Personal settings, stored on the server (org.user_settings) so they follow the user to every device; each change
 * is saved at once and pushed to the user's other open sessions by the Gateway.
 */
export default function SettingsPage({ saveSettings = api.saveSettings }: { saveSettings?: (settings: UserSettings) => Promise<UserSettings> }) {
  const { t, i18n } = useTranslation();
  const { message } = AntApp.useApp();
  const settings = useSession((s) => s.settings);
  const chooseBusy = useSession((s) => s.me?.chooseBusyOption ?? false);
  const chooseVoicemail = useSession((s) => s.me?.chooseVoicemail ?? false);
  const endToEndCalls = useSession((s) => s.me?.endToEndCalls ?? false);
  const tracking = useSession((s) => s.me?.attendanceTracking ?? "EnabledUserOverride");
  const surveysOptional = useSession((s) => s.me?.callSurveys) === "EnabledUserOverride";
  const appSetup = useSession((s) => s.me?.appSetup);
  const setSettings = useSession((s) => s.setSettings);
  const zones = useMemo(() => timeZones(), []);
  const language = i18n.language;
  // Each change shows at once and is saved in turn: one made while the last is still on its way waits for it, and is not lost (BUG-221).
  const saving = useRef(false);
  const waiting = useRef<Partial<UserSettings>>({});
  const flush = async () => {
    if (saving.current) return;
    saving.current = true;
    while (Object.keys(waiting.current).length > 0) {
      const sent = waiting.current;
      const before = kept.current;
      waiting.current = {};
      try {
        const saved = await saveSettings({ ...useSession.getState().settings, ...sent });
        kept.current = saved;
        setSettings({ ...saved, ...waiting.current });
        if (Object.keys(waiting.current).length === 0) void message.success(t("settings.saved"));
      } catch (e) {
        setSettings({ ...before, ...waiting.current });
        void message.error(t("settings.saveFailed", { reason: e instanceof ApiError ? e.title || e.code : String(e) }));
      }
    }
    saving.current = false;
  };
  // What the server has: where a refused change goes back to.
  const kept = useRef(settings);
  const changeMany = (values: Partial<UserSettings>) => {
    if (!saving.current) kept.current = useSession.getState().settings;
    waiting.current = { ...waiting.current, ...values };
    setSettings({ ...useSession.getState().settings, ...values });
    void flush();
  };
  const change = <K extends keyof UserSettings>(key: K, value: UserSettings[K]) => changeMany({ [key]: value } as Partial<UserSettings>);
  const defaultWeekStart = localeWeekStart(language);
  // The settings search box (T-584), applied again after every render so settings that appear later are filtered too.
  const [search, setSearch] = useState("");
  const [found, setFound] = useState(-1);
  const form = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const shown = filterSettings(form.current, search);
    setFound((current) => (current === shown ? current : shown));
  });

  // One part of the settings at a time (T-956); a search looks through all of them.
  const [section, setSection] = useState<SettingsSection>("general");
  const open = search.trim() === "" ? section : null;
  useEffect(() => {
    const go = () => {
      const target = window.location.hash.slice(1);
      const named = SETTINGS_SECTIONS.find((name) => name === target);
      const element = target ? document.getElementById(target) : null;
      const found = named ?? element?.closest<HTMLElement>("[data-section]")?.dataset.section as SettingsSection | undefined;
      if (!found) return;
      setSearch("");
      setSection(found);
      // Once the part is open: a closed one has no place to scroll to.
      if (element) window.requestAnimationFrame(() => element.scrollIntoView?.({ block: "start" }));
    };
    go();
    window.addEventListener(SETTINGS_OPEN, go);
    return () => window.removeEventListener(SETTINGS_OPEN, go);
  }, []);

  return (
    <div className="bc-page bc-settings-page">
      <Typography.Title level={1}>{t("settings.title")}</Typography.Title>
      <Input.Search className="bc-settings-search" allowClear placeholder={t("settings.search")} aria-label={t("settings.search")}
        value={search} onChange={(e) => setSearch(e.target.value)} />
      {search.trim() !== "" && found === 0 && <p role="status">{t("settings.searchNone")}</p>}
      <div className="bc-settings-columns">
      <nav className="bc-settings-nav" aria-label={t("settings.title")}>
        {SETTINGS_SECTIONS.map((name) => <button key={name} type="button" aria-current={open === name ? "true" : undefined}
          onClick={() => { setSearch(""); setSection(name); window.scrollTo?.({ top: 0 }); form.current?.closest("main")?.scrollTo?.({ top: 0 }); }}>{t(`settings.section_${name}`)}</button>)}
      </nav>
      <div ref={form} className="bc-settings-body">
      <Form layout="vertical" className="bc-settings">
        <Section name="general" open={open}>
        {inDesktopApp() ? <DesktopAppCard /> : <GetDesktopAppCard />}
        <Card title={<h2 className="bc-card-title">{t("settings.regional")}</h2>}>
          <Form.Item label={t("settings.language")} htmlFor="bc-language">
            <Select
              id="bc-language"
              value={settings.language ?? ""}
              onChange={(v: string) => change("language", v === "" ? null : v)}
              options={[
                { value: "", label: t("settings.languageAuto", { lang: t(`languageName.${DEFAULT_LANGUAGE}`) }) },
                ...supportedLanguages.map((l) => ({ value: l, label: t(`languageName.${l}`) })),
              ]}
            />
          </Form.Item>
          <Form.Item label={t("settings.timeZone")} htmlFor="bc-zone">
            <Select
              id="bc-zone"
              showSearch
              value={settings.timeZone ?? ""}
              onChange={(v: string) => change("timeZone", v === "" ? null : v)}
              options={[
                { value: "", label: t("settings.timeZoneAuto", { zone: browserTimeZone() }) },
                ...zones.map((z) => ({ value: z, label: z })),
              ]}
            />
          </Form.Item>
          <Form.Item label={t("settings.hourCycle")} htmlFor="bc-hours">
            <Radio.Group
              id="bc-hours"
              optionType="button"
              value={settings.hourCycle ?? ""}
              onChange={(e) => change("hourCycle", e.target.value === "" ? null : (e.target.value as "h12" | "h23"))}
              options={[
                { value: "", label: t("settings.hourCycleAuto") },
                { value: "h12", label: t("settings.hourCycle12") },
                { value: "h23", label: t("settings.hourCycle24") },
              ]}
            />
          </Form.Item>
          <Form.Item label={t("settings.weekStart")} htmlFor="bc-week">
            <Select
              id="bc-week"
              value={settings.weekStart ?? -1}
              onChange={(v: number) => change("weekStart", v < 0 ? null : v)}
              options={[
                { value: -1, label: t("settings.weekStartAuto", { day: weekdayName(defaultWeekStart, language) }) },
                ...Array.from({ length: 7 }, (_, d) => ({ value: d, label: weekdayName(d, language) })),
              ]}
            />
          </Form.Item>
          <Typography.Text type="secondary" data-testid="time-preview">
            {t("settings.preview", { time: formatDateTime(new Date(), language, settings) })}
          </Typography.Text>
        </Card>
        <EfficiencyCard />
        <ChannelOpeningCard />
        <NamePronunciationCard />
        </Section>
        <Section name="appearance" open={open}>
        <Card title={<h2 className="bc-card-title">{t("settings.appearance")}</h2>}>
          <Form.Item label={t("settings.theme")} htmlFor="bc-theme">
            <Radio.Group
              id="bc-theme"
              optionType="button"
              value={settings.theme}
              onChange={(e) => change("theme", e.target.value as UserSettings["theme"])}
              options={[
                { value: "system", label: t("settings.themeSystem") },
                { value: "light", label: t("settings.themeLight") },
                { value: "dark", label: t("settings.themeDark") },
                { value: "contrast", label: t("settings.themeContrast") },
              ]}
            />
          </Form.Item>
          <Form.Item label={t("settings.darkCalls")} htmlFor="bc-dark-calls">
            <Switch id="bc-dark-calls" checked={settings.darkCalls === true} onChange={(v) => change("darkCalls", v)} />
          </Form.Item>
          <Form.Item label={t("settings.appBarLabels")} htmlFor="bc-app-bar-labels" extra={t("settings.appBarLabelsHelp")}>
            <Switch id="bc-app-bar-labels" checked={settings.appBarLabels !== false} onChange={(value) => change("appBarLabels", value)} />
          </Form.Item>
          <Form.Item label={t("settings.autoCollapseAppBar")} htmlFor="bc-auto-collapse" extra={t("settings.autoCollapseAppBarHelp")}>
            <Switch id="bc-auto-collapse" checked={settings.autoCollapseAppBar === true} disabled={settings.appBarLabels === false}
              onChange={(value) => change("autoCollapseAppBar", value)} />
          </Form.Item>
          <Form.Item label={t("settings.chatListPreviews")} extra={t("settings.chatListPreviewsHelp")} htmlFor="bc-list-previews">
            <Switch id="bc-list-previews" checked={settings.chatListPreviews ?? (settings.density !== "compact" && settings.chatLayout !== "combined")} onChange={(value) => change("chatListPreviews", value)} />
          </Form.Item>
          <Form.Item label={t("settings.density")} htmlFor="bc-density">
            <Radio.Group
              id="bc-density"
              optionType="button"
              value={settings.density}
              onChange={(e) => change("density", e.target.value as UserSettings["density"])}
              options={[
                { value: "comfortable", label: t("settings.densityComfortable") },
                { value: "compact", label: t("settings.densityCompact") },
              ]}
            />
          </Form.Item>
          <Form.Item label={t("settings.fontScale")} htmlFor="bc-font">
            <Radio.Group
              id="bc-font"
              optionType="button"
              value={settings.fontScale}
              onChange={(e) => change("fontScale", e.target.value as FontScale)}
              options={fontScales.map((f) => ({ value: f, label: t("settings.fontScaleValue", { pct: f }) }))}
            />
          </Form.Item>
          <Form.Item label={t("settings.chatLayout")} htmlFor="bc-chat-layout">
            <Select
              id="bc-chat-layout"
              value={settings.chatLayout ?? "separate"}
              onChange={(v: "separate" | "combined") => change("chatLayout", v)}
              options={[
                { value: "separate", label: t("settings.chatLayoutSeparate") },
                { value: "combined", label: t("settings.chatLayoutCombined") },
              ]}
            />
          </Form.Item>
        </Card>
        <AppBarCard settings={settings} setup={appSetup} apply={changeMany} />
        </Section>
        <Section name="notifications" open={open}>
        <NotificationsCard settings={settings} change={change} />
        <ChannelNotificationsCard />
        </Section>
        <Section name="calls" open={open}>
        <Card title={<h2 className="bc-card-title">{t("settings.incomingCalls")}</h2>}>
          {chooseBusy && <Form.Item label={t("settings.busyOnBusy")} htmlFor="bc-busy">
            <Select
              id="bc-busy"
              value={settings.busyOnBusy ?? "Disabled"}
              onChange={(v: "Disabled" | "Enabled" | "Unanswered") => change("busyOnBusy", v)}
              options={[
                { value: "Disabled", label: t("settings.busyRing") },
                { value: "Enabled", label: t("settings.busySignal") },
                { value: "Unanswered", label: t("settings.busyUnanswered") },
              ]}
            />
          </Form.Item>}
          {/* "Unanswered calls are forwarded to voicemail" (T-760), when my calling policy lets me choose. */}
          {chooseVoicemail && <Form.Item label={t("settings.voicemail")} extra={t("settings.voicemailHelp")} htmlFor="bc-voicemail">
            <Switch id="bc-voicemail" checked={settings.voicemail !== false} onChange={(v) => change("voicemail", v)} />
          </Form.Item>}
          {/* "Ring for this many seconds before redirecting" (T-762): one-on-one calls to me. */}
          <Form.Item label={t("settings.ringSeconds")} htmlFor="bc-ring-seconds">
            <Select id="bc-ring-seconds" value={settings.ringSeconds ?? 30} onChange={(v: number) => change("ringSeconds", v)}
              options={[5, 10, 15, 20, 30, 40, 50, 60].map((s) => ({ value: s, label: t("settings.ringSecondsValue", { seconds: s }) }))} />
          </Form.Item>
        </Card>
        <CallHandlingCard settings={settings} apply={changeMany} />
        <AnswerRulesCard settings={settings} apply={changeMany} />
        <VoicemailGreetingCard />
        <TypedGreetingsCard settings={settings} apply={changeMany} />
        </Section>
        <Section name="devices" open={open}>
        <DeviceSettings />
        </Section>
        <Section name="shortcuts" open={open}>
        <Card title={<h2 className="bc-card-title">{t("settings.messages")}</h2>}>
          <Form.Item label={t("settings.enterKey")} extra={t("settings.enterKeyHelp")} htmlFor="bc-enter-key">
            <Select id="bc-enter-key" value={settings.enterKey ?? "send"} style={{ minWidth: 200 }} onChange={(value) => change("enterKey", value)}
              options={(["send", "newline"] as const).map((value) => ({ value, label: t(`settings.enterKey_${value}`) }))} />
          </Form.Item>
          <Form.Item label={t("settings.quickReactions")} extra={t("settings.quickReactionsHelp", { count: MAX_QUICK_REACTIONS })}>
            <QuickReactionsSetting value={settings.quickReactions ?? []} onChange={(list) => change("quickReactions", list)} />
          </Form.Item>
          <Form.Item label={t("settings.scheduleSuggestions")} extra={t("settings.scheduleSuggestionsHelp")} htmlFor="bc-schedule-suggestions">
            <Switch id="bc-schedule-suggestions" checked={settings.scheduleSendSuggestions !== false} onChange={(value) => change("scheduleSendSuggestions", value)} />
          </Form.Item>
        </Card>
        <MessageShortcutsCard settings={settings} apply={changeMany} />
        <SignLanguageCard settings={settings} apply={changeMany} />
        </Section>
        <Section name="privacy" open={open}>
        <Card title={<h2 className="bc-card-title">{t("settings.privacy")}</h2>}>
          <Form.Item label={t("settings.readReceipts")} extra={t("settings.readReceiptsHelp")} htmlFor="bc-receipts">
            <Switch id="bc-receipts" checked={settings.readReceiptsEnabled} onChange={(v) => change("readReceiptsEnabled", v)} />
          </Form.Item>
          {/* "Include attendees in the report" (T-800): opted in or out here, unless my policy says Always or Never. */}
          <Form.Item label={t("settings.identifyInAttendance")} htmlFor="bc-attendance-identity"
            extra={tracking === "Always" ? t("settings.identifyInAttendanceAlways") : tracking === "Never" ? t("settings.identifyInAttendanceNever") : t("settings.identifyInAttendanceHelp")}>
            <Switch id="bc-attendance-identity" disabled={tracking === "Always" || tracking === "Never"}
              checked={tracking === "Always" || (tracking !== "Never" && (tracking === "DisabledUserOverride" ? settings.identifyInAttendance === true : settings.identifyInAttendance !== false))}
              onChange={(v) => change("identifyInAttendance", v)} />
          </Form.Item>
          {/* ReceiveSurveysMode EnabledUserOverride: "receive the survey and allow them to opt out" (T-803). */}
          {surveysOptional && <Form.Item label={t("settings.callSurveys")} extra={t("settings.callSurveysHelp")} htmlFor="bc-call-surveys">
            <Switch id="bc-call-surveys" checked={settings.callSurveys !== false} onChange={(v) => change("callSurveys", v)} />
          </Form.Item>}
          {/* T-892: "Set my status to Do not disturb when I'm sharing my screen", on by default. */}
          <Form.Item label={t("settings.dndWhenSharing")} extra={t("settings.dndWhenSharingHelp")} htmlFor="bc-dnd-sharing">
            <Switch id="bc-dnd-sharing" checked={settings.doNotDisturbWhenSharing !== false} onChange={(v) => change("doNotDisturbWhenSharing", v)} />
          </Form.Item>
          <Form.Item label={t("settings.keyboardUnmute")} extra={t("settings.keyboardUnmuteHelp")} htmlFor="bc-keyboard-unmute">
            <Switch id="bc-keyboard-unmute" checked={settings.keyboardUnmute === true} onChange={(v) => change("keyboardUnmute", v)} />
          </Form.Item>
          {/* "Select Privacy on the left and then select the toggle next to End-to-end encrypted calls" (T-790). */}
          {endToEndCalls && <Form.Item label={t("settings.endToEndCalls")} extra={t("settings.endToEndCallsHelp")} htmlFor="bc-e2ee">
            <Switch id="bc-e2ee" checked={settings.endToEndEncryptedCalls === true} onChange={(v) => change("endToEndEncryptedCalls", v)} />
          </Form.Item>}
          <BlockedContacts />
        </Card>
        </Section>
      </Form>
      </div>
      </div>
    </div>
  );
}

/**
 * My app bar (T-237), when my app setup policy allows user pinning: unpin apps (the admin's too), pin others below the admin's,
 * and reorder my own pins. Microsoft Learn "Manage agents and app setup policies in Microsoft Teams" (read 2026-12-07).
 */
function AppBarCard({ settings, setup, apply }: { settings: UserSettings; setup: { pinnedApps: string[]; userPinning: boolean } | undefined;
  apply: (values: Partial<UserSettings>) => void }) {
  const { t } = useTranslation();
  const bar = appBar(setup, settings);
  if (!bar.userPinning) return null;
  const mine = settings.pinnedApps ?? [];
  const unpinned = settings.unpinnedApps ?? [];
  const own = (key: string) => !bar.admin.includes(key) || unpinned.includes(key);
  const pin = (key: string) => (bar.admin.includes(key)
    ? apply({ unpinnedApps: unpinned.filter((k) => k !== key), pinnedApps: mine.filter((k) => k !== key) })
    : apply({ pinnedApps: [...mine.filter((k) => k !== key), key] }));
  const unpin = (key: string) => apply(bar.admin.includes(key)
    ? { unpinnedApps: [...unpinned.filter((k) => k !== key), key], pinnedApps: mine.filter((k) => k !== key) }
    : { pinnedApps: mine.filter((k) => k !== key) });
  const ownPins = bar.pinned.map((a) => a.key as string).filter(own);
  const move = (key: string, by: -1 | 1) => {
    const order = [...ownPins];
    const at = order.indexOf(key);
    [order[at], order[at + by]] = [order[at + by]!, order[at]!];
    apply({ pinnedApps: order });
  };
  return <Card id="app-bar" title={<h2 className="bc-card-title">{t("settings.appBar")}</h2>}>
    <Typography.Paragraph type="secondary">{t("settings.appBarHelp")}</Typography.Paragraph>
    <ul className="bc-settings-apps" aria-label={t("settings.appBarPinned")}>
      {bar.pinned.map((a) => {
        const at = ownPins.indexOf(a.key);
        return <li key={a.key}>
          <span>{t(`nav.${a.key}`)}</span>
          {at < 0 && <Typography.Text type="secondary">{t("settings.pinnedByOrg")}</Typography.Text>}
          {at > 0 && <button type="button" onClick={() => move(a.key, -1)} aria-label={t("settings.moveUp", { name: t(`nav.${a.key}`) })}>↑</button>}
          {at >= 0 && at < ownPins.length - 1 && <button type="button" onClick={() => move(a.key, 1)}
            aria-label={t("settings.moveDown", { name: t(`nav.${a.key}`) })}>↓</button>}
          <button type="button" onClick={() => unpin(a.key)}>{t("settings.unpin", { name: t(`nav.${a.key}`) })}</button>
        </li>;
      })}
    </ul>
    {bar.more.length > 0 && <ul className="bc-settings-apps" aria-label={t("nav.more")}>
      {bar.more.map((a) => <li key={a.key}>
        <span>{t(`nav.${a.key}`)}</span>
        <button type="button" onClick={() => pin(a.key)}>{t("settings.pin", { name: t(`nav.${a.key}`) })}</button>
      </li>)}
    </ul>}
  </Card>;
}

/** Web Push for this browser (spec 8.4): on asks the browser's permission and subscribes, off unsubscribes. */
function NotificationsCard({ settings, change }: { settings: UserSettings; change: <K extends keyof UserSettings>(key: K, value: UserSettings[K]) => void }) {
  const windowsQuiet = useWindowsQuiet();
  const { t, i18n } = useTranslation();
  const { message } = AntApp.useApp();
  const quiet = settings.quietHours ?? { enabled: false, start: "22:00", end: "07:00", days: [] };
  const [joinBar, setJoinBar] = useState(joinBarShown);
  const [enabled, setEnabled] = useState(false);
  const [busy, setBusy] = useState(false);
  const supported = pushSupported();
  // Apps appear once they have notified the person (T-090); turning one off keeps its notifications out of the feed.
  const apps = useQuery({ queryKey: ["notifying-apps"], queryFn: api.notifyingApps, retry: false });
  const muted = settings.mutedApps ?? [];
  const feedOnly = settings.feedOnlyApps ?? [];
  useEffect(() => { void pushEnabled().then(setEnabled).catch(() => setEnabled(false)); }, []);
  const toggle = async (on: boolean) => {
    setBusy(true);
    try {
      if (on) {
        const done = await enablePush();
        setEnabled(done);
        if (!done) void message.warning(t("settings.pushRefused"));
      } else {
        await disablePush();
        setEnabled(false);
      }
    } catch {
      void message.error(t("settings.pushFailed"));
    } finally { setBusy(false); }
  };
  const alerted = useAlertPeople();
  const [alertQuery, setAlertQuery] = useState("");
  const alertFound = usePeopleSearch(alertQuery);
  return <Card id="notifications" title={<h2 className="bc-card-title">{t("settings.notifications")}</h2>}>
    <Form.Item label={t("settings.push")} extra={supported ? t("settings.pushHelp") : t("settings.pushUnsupported")} htmlFor="bc-push">
      <Switch id="bc-push" checked={enabled} disabled={!supported || busy} onChange={(value) => void toggle(value)} />
    </Form.Item>
    <Form.Item label={t("settings.missedEmail")} extra={t("settings.missedEmailHelp")} htmlFor="bc-missed">
      <Select id="bc-missed" value={settings.missedActivityEmail ?? "hourly"} style={{ minWidth: 200 }} onChange={(value) => change("missedActivityEmail", value)}
        options={(["hourly", "daily", "off"] as const).map((value) => ({ value, label: t(`settings.missedEmail_${value}`) }))} />
    </Form.Item>
    <Form.Item label={t("settings.reminders")} extra={t("settings.remindersHelp")} htmlFor="bc-reminders">
      <Select id="bc-reminders" value={settings.reminderNotifications ?? "both"} style={{ minWidth: 200 }} onChange={(value) => change("reminderNotifications", value)}
        options={(["both", "feed", "banner"] as const).map((value) => ({ value, label: t(`settings.reminders_${value}`) }))} />
    </Form.Item>
    {/* The chat list's system sections (T-823; Message Center MC1269864: "Direct users to Settings > Chats and channels to manage these sections"). */}
    <Form.Item label={t("settings.mutedChatsSection")} extra={t("settings.mutedChatsSectionHelp")} htmlFor="bc-muted-section">
      <Switch id="bc-muted-section" checked={settings.mutedChatsSection !== false} onChange={(value) => change("mutedChatsSection", value)} />
    </Form.Item>
    <Form.Item label={t("settings.meetingChatsSection")} extra={t("settings.meetingChatsSectionHelp")} htmlFor="bc-meeting-section">
      <Switch id="bc-meeting-section" checked={settings.meetingChatsSection === true} onChange={(value) => change("meetingChatsSection", value)} />
    </Form.Item>
    <Form.Item label={t("settings.systemSectionOrder")} htmlFor="bc-section-order">
      <Select id="bc-section-order" value={settings.systemSectionOrder?.[0] === "muted" ? "muted" : "meetings"} style={{ minWidth: 260 }}
        onChange={(first) => change("systemSectionOrder", first === "muted" ? ["muted", "meetings"] : ["meetings", "muted"])}
        options={(["meetings", "muted"] as const).map((value) => ({ value, label: t(`settings.systemSectionFirst_${value}`) }))} />
    </Form.Item>
    {/* Chat and channel notifications (T-576). */}
    <Form.Item label={t("settings.chatNotifications")} extra={t("settings.chatNotificationsHelp")}>
      <div className="bc-calendar-notifications">
        {(["mentions", "teamMentions", "tags", "replies", "reactions", "followed"] as const).map((kind) => <label key={kind} className="bc-choice-row"><span>{t(`settings.chat_${kind}`)}</span>
          <Select aria-label={t(`settings.chat_${kind}`)} value={settings.chatNotifications?.[kind] ?? "both"} style={{ minWidth: 200 }}
            onChange={(value) => change("chatNotifications", { ...settings.chatNotifications, [kind]: value })}
            options={(["both", "feed", "off"] as const).map((value) => ({ value, label: t(`settings.calendarShow_${value}`) }))} /></label>)}
      </div>
    </Form.Item>
    {/* Calendar notifications (T-567; Microsoft Support "Manage notifications in Microsoft Teams", read 2026-12-15). */}
    <Form.Item label={t("settings.calendarNotifications")} extra={t("settings.calendarNotificationsHelp")}>
      <div className="bc-calendar-notifications">
        {(["invites", "updates", "cancellations", "forwarded"] as const).map((kind) => <label key={kind} className="bc-choice-row"><span>{t(`settings.calendar_${kind}`)}</span>
          <Select aria-label={t(`settings.calendar_${kind}`)} value={settings.calendarNotifications?.[kind] ?? "both"} style={{ minWidth: 200 }}
            onChange={(value) => change("calendarNotifications", { ...settings.calendarNotifications, [kind]: value })}
            options={(["both", "feed", "off"] as const).map((value) => ({ value, label: t(`settings.calendarShow_${value}`) }))} /></label>)}
      </div>
    </Form.Item>
    <Form.Item label={t("settings.meetingStartNotifications")} htmlFor="bc-meeting-start">
      <Switch id="bc-meeting-start" checked={settings.meetingStartNotifications !== false} onChange={(value) => change("meetingStartNotifications", value)} />
    </Form.Item>
    <Form.Item label={t("settings.meetingReminder")} htmlFor="bc-meeting-reminder" extra={t("settings.meetingReminderHelp")}>
      <Select id="bc-meeting-reminder" value={settings.meetingReminder ?? DEFAULT_REMINDER} onChange={(value: number) => change("meetingReminder", value)}
        options={REMINDERS.map((value) => ({ value: value as number, label: t(`meeting.reminder_${value}`) }))} />
    </Form.Item>
    <Form.Item label={t("settings.meetNowStartNotifications")} htmlFor="bc-meet-now-start">
      <Switch id="bc-meet-now-start" checked={settings.meetNowStartNotifications !== false} onChange={(value) => change("meetNowStartNotifications", value)} />
    </Form.Item>
    {/* T-687: kept on this device. */}
    <Form.Item label={t("settings.meetingJoinBar")} htmlFor="bc-meeting-join-bar" extra={t("settings.meetingJoinBarHelp")}>
      <Switch id="bc-meeting-join-bar" checked={joinBar} onChange={(on) => {
        setJoinBar(on);
        if (on) localStorage.removeItem(JOIN_BAR_KEY); else localStorage.setItem(JOIN_BAR_KEY, "off");
        window.dispatchEvent(new Event("bc-join-bar"));
      }} />
    </Form.Item>
    {/* Meeting chat notifications (T-565; Microsoft Support "Manage notifications in Microsoft Teams", read 2026-12-15). */}
    <Form.Item label={t("settings.meetingChatAccepted")} htmlFor="bc-meeting-chat-accepted">
      <Select id="bc-meeting-chat-accepted" value={settings.meetingChatAccepted ?? "on"} style={{ minWidth: 260 }} onChange={(value) => change("meetingChatAccepted", value)}
        options={(["on", "muteUntilJoin", "mute"] as const).map((value) => ({ value, label: t(`settings.meetingChat_${value}`) }))} />
    </Form.Item>
    <Form.Item label={t("settings.meetingChatTentative")} htmlFor="bc-meeting-chat-tentative">
      <Select id="bc-meeting-chat-tentative" value={settings.meetingChatTentative ?? "muteUntilJoin"} style={{ minWidth: 260 }} onChange={(value) => change("meetingChatTentative", value)}
        options={(["muteUntilJoin", "on", "mute"] as const).map((value) => ({ value, label: t(`settings.meetingChat_${value}`) }))} />
    </Form.Item>
    <Form.Item label={t("settings.sideChats")} extra={t("settings.sideChatsHelp")} htmlFor="bc-side-chats">
      <Switch id="bc-side-chats" checked={settings.meetingSideChats !== false} onChange={(value) => change("meetingSideChats", value)} />
    </Form.Item>
    <Form.Item label={t("settings.ringtone")} htmlFor="bc-ringtone">
      <div className="bc-ringtone">
        <Select id="bc-ringtone" value={settings.ringtone ?? "classic"} style={{ minWidth: 200 }} onChange={(value) => change("ringtone", value)}
          options={(Object.keys(RINGTONES) as RingtoneName[]).map((value) => ({ value, label: t(`settings.ringtone_${value}`) }))} />
        <Button onClick={() => { const stop = startRing(settings.ringtone ?? "classic", true); window.setTimeout(stop, 2500); }}>{t("settings.ringtonePlay")}</Button>
      </div>
    </Form.Item>
    {/* "ringtones for your normal calls and forwarded calls" (T-771). */}
    <Form.Item label={t("settings.forwardedRingtone")} htmlFor="bc-forwarded-ringtone">
      <div className="bc-ringtone">
        <Select id="bc-forwarded-ringtone" value={settings.forwardedRingtone ?? "classic"} style={{ minWidth: 200 }}
          onChange={(value) => change("forwardedRingtone", value)}
          options={(Object.keys(RINGTONES) as RingtoneName[]).map((value) => ({ value, label: t(`settings.ringtone_${value}`) }))} />
        <Button aria-label={t("settings.forwardedRingtonePlay")}
          onClick={() => { const stop = startRing(settings.forwardedRingtone ?? "classic", true); window.setTimeout(stop, 2500); }}>{t("settings.ringtonePlay")}</Button>
      </div>
    </Form.Item>
    {/* "Under Viewing incoming calls, select Large window or Small window." (T-771) */}
    <Form.Item label={t("settings.incomingCallWindow")} htmlFor="bc-incoming-window">
      <Select id="bc-incoming-window" value={settings.incomingCallWindow ?? "small"} style={{ minWidth: 200 }}
        onChange={(value: "small" | "large") => change("incomingCallWindow", value)}
        options={[{ value: "small", label: t("settings.smallWindow") }, { value: "large", label: t("settings.largeWindow") }]} />
    </Form.Item>
    {windowsQuiet && <p role="note" className="bc-settings-note">{t("settings.windowsQuiet")}</p>}
    {/* Banner position and size (T-570). */}
    <Form.Item label={t("settings.bannerPosition")} htmlFor="bc-banner-position">
      <Select id="bc-banner-position" value={settings.bannerPosition ?? "bottomRight"} style={{ minWidth: 200 }} onChange={(value) => change("bannerPosition", value)}
        options={(["bottomRight", "topRight", "bottomLeft", "topLeft"] as const).map((value) => ({ value, label: t(`settings.bannerPosition_${value}`) }))} />
    </Form.Item>
    <Form.Item label={t("settings.bannerSize")} htmlFor="bc-banner-size">
      <Select id="bc-banner-size" value={settings.bannerSize ?? "comfy"} style={{ minWidth: 200 }} onChange={(value) => change("bannerSize", value)}
        options={(["comfy", "compact"] as const).map((value) => ({ value, label: t(`settings.bannerSize_${value}`) }))} />
    </Form.Item>
    {/* "Test notification" (T-573): a sample banner where and as big as chosen, with the sound if it is on. */}
    <Form.Item>
      <Button onClick={() => { if (settings.notificationSound && settings.muteAllNotifications !== true) playChime();
        notification.open({ key: "bc-test-notification", message: t("settings.testNotificationTitle"), description: t("settings.testNotificationText") }); }}>
        {t("settings.testNotification")}</Button>
    </Form.Item>
    <Form.Item label={t("settings.notificationPreview")} extra={t("settings.notificationPreviewHelp")} htmlFor="bc-preview">
      <Switch id="bc-preview" checked={settings.notificationPreview !== false} onChange={(value) => change("notificationPreview", value)} />
    </Form.Item>
    <Form.Item label={t("settings.availabilityAlerts")}>
      {alerted.length > 0 && <ul className="bc-alert-people">{alerted.map((person) => <li key={person.userId}>{person.name}
        <Button size="small" aria-label={t("settings.availabilityAlertOff", { name: person.name })}
          onClick={() => setAvailabilityAlert(person, false)}>{t("settings.turnOff")}</Button></li>)}</ul>}
      {/* "Manage notifications", then enter contact names (T-578). */}
      <Input aria-label={t("settings.availabilityAlertAdd")} placeholder={t("settings.availabilityAlertAdd")} value={alertQuery} allowClear
        style={{ maxWidth: 360 }} onChange={(e) => setAlertQuery(e.target.value)} />
      {alertFound.length > 0 && <ul className="bc-meeting-found">{alertFound.filter((p) => !alerted.some((a) => a.userId === p.userId)).map((p) =>
        <li key={p.userId}><button type="button" onClick={() => { setAvailabilityAlert({ userId: p.userId, name: p.displayName }, true); setAlertQuery(""); }}>
          {p.displayName}</button></li>)}</ul>}
    </Form.Item>
    <OutsideActivitySetting />
    {/* Call waiting beep (T-774): "Play sounds while I'm busy or in a meeting". */}
    <Form.Item label={t("settings.callWaitingBeep")} extra={t("settings.callWaitingBeepHelp")} htmlFor="bc-waiting-beep">
      <Switch id="bc-waiting-beep" checked={settings.callWaitingBeep !== false} onChange={(value) => change("callWaitingBeep", value)} />
    </Form.Item>
    <Form.Item label={t("settings.notificationsDuringCalls")} extra={t("settings.notificationsDuringCallsHelp")} htmlFor="bc-during-calls">
      <Switch id="bc-during-calls" checked={settings.notificationsDuringCalls !== false} onChange={(value) => change("notificationsDuringCalls", value)} />
    </Form.Item>
    <Form.Item label={t("settings.sound")} htmlFor="bc-sound">
      <Switch id="bc-sound" checked={settings.notificationSound} onChange={(value) => change("notificationSound", value)} />
    </Form.Item>
    {/* A sound per kind of notification (T-574). */}
    <Form.Item label={t("settings.notificationSounds")}>
      <div className="bc-notification-sounds">
        {SOUND_KINDS.map((kind) => <div key={kind} className="bc-choice-row">
          <label htmlFor={`bc-sound-${kind}`}>{t(`settings.soundKind_${kind}`)}</label>
          <Select id={`bc-sound-${kind}`} value={settings.notificationSounds?.[kind] ?? "chime"} style={{ minWidth: 160 }}
            onChange={(value) => change("notificationSounds", { ...settings.notificationSounds, [kind]: value })}
            options={(Object.keys(CHIMES) as ChimeName[]).map((value) => ({ value, label: t(`settings.chime_${value}`) }))} />
          <Button aria-label={t("settings.playSound", { name: t(`settings.soundKind_${kind}`) })}
            onClick={() => playChime(settings.notificationSounds?.[kind] ?? "chime")}>{t("settings.ringtonePlay")}</Button>
        </div>)}
      </div>
    </Form.Item>
    <Form.Item label={t("settings.muteAll")} htmlFor="bc-mute-all">
      <Switch id="bc-mute-all" checked={settings.muteAllNotifications === true} onChange={(value) => change("muteAllNotifications", value)} />
    </Form.Item>
    <PauseNotifications until={settings.notificationsPausedUntil ?? null} onChange={(value) => change("notificationsPausedUntil", value)} />
    <Form.Item label={t("settings.urgentSound")} htmlFor="bc-urgent-sound">
      <Switch id="bc-urgent-sound" checked={settings.urgentSound !== false} onChange={(value) => change("urgentSound", value)} />
    </Form.Item>
    <Form.Item label={t("settings.callSounds")} htmlFor="bc-call-sounds">
      <Switch id="bc-call-sounds" checked={settings.callSounds !== false} onChange={(value) => change("callSounds", value)} />
    </Form.Item>
    <Form.Item label={t("settings.quiet")} extra={t("settings.quietHelp")} htmlFor="bc-quiet">
      <Switch id="bc-quiet" checked={quiet.enabled} onChange={(value) => change("quietHours", { ...quiet, enabled: value })} />
    </Form.Item>
    {quiet.enabled && <>
      <div className="bc-quiet-hours">
        <label>{t("settings.quietFrom")}<input type="time" value={quiet.start} onChange={(event) => event.target.value && change("quietHours", { ...quiet, start: event.target.value })} /></label>
        <label>{t("settings.quietTo")}<input type="time" value={quiet.end} onChange={(event) => event.target.value && change("quietHours", { ...quiet, end: event.target.value })} /></label>
      </div>
      <fieldset className="bc-quiet-days"><legend>{t("settings.quietDays")}</legend>
        {[0, 1, 2, 3, 4, 5, 6].map((day) => <label key={day}><input type="checkbox" checked={quiet.days.includes(day)}
          onChange={(event) => change("quietHours", { ...quiet, days: event.target.checked ? [...quiet.days, day].sort() : quiet.days.filter((item) => item !== day) })} />
          {weekdayName(day, i18n.language)}</label>)}
      </fieldset>
    </>}
    {(apps.data ?? []).length > 0 && <fieldset className="bc-quiet-days"><legend>{t("settings.appNotifications")}</legend>
      {apps.data!.map((app) => <label key={app.botId}><Switch size="small" checked={!muted.includes(app.botId)} aria-label={app.name}
        onChange={(on) => change("mutedApps", on ? muted.filter((id) => id !== app.botId) : [...muted, app.botId])} /> {app.name}
        {!muted.includes(app.botId) && <Select size="small" aria-label={t("settings.appShowIn", { name: app.name })} style={{ minWidth: 180 }}
          value={feedOnly.includes(app.botId) ? "feed" : "both"}
          onChange={(value) => change("feedOnlyApps", value === "feed" ? [...feedOnly, app.botId] : feedOnly.filter((id) => id !== app.botId))}
          options={(["both", "feed"] as const).map((value) => ({ value, label: t(`settings.calendarShow_${value}`) }))} />}</label>)}
    </fieldset>}
  </Card>;
}

/**
 * My quick reactions (T-427; Microsoft Support "Like or react to messages in Microsoft Teams", read 2026-12-14: "You can choose up to
 * five of your favorite emoji to use as quick reactions"): remove one, add one from the whole list (organisation emoji too), or go
 * back to BlueChat's own six. Choosing starts from the six shown now.
 */
export function QuickReactionsSetting({ value, onChange }: { value: string[]; onChange: (list: string[]) => void }) {
  const { t } = useTranslation();
  const [adding, setAdding] = useState(false);
  const shown: readonly string[] = value.length ? value : QUICK_REACTIONS;
  return <div className="bc-quick-reactions" id="quick-reactions">
    <ul aria-label={t("settings.quickReactions")}>{shown.map((emoji) => <li key={emoji}><EmojiGlyph value={emoji} />
      {shown.length > 1 && <button type="button" aria-label={t("settings.quickReactionRemove", { emoji })}
        onClick={() => onChange(shown.filter((item) => item !== emoji))}>×</button>}</li>)}</ul>
    {shown.length < MAX_QUICK_REACTIONS && <Button size="small" aria-expanded={adding} onClick={() => setAdding((open) => !open)}>{t("settings.quickReactionAdd")}</Button>}
    {value.length > 0 && <Button size="small" type="link" onClick={() => onChange([])}>{t("settings.quickReactionsReset")}</Button>}
    {adding && <EmojiPicker custom label={t("settings.quickReactionAdd")} onClose={() => setAdding(false)} onPick={(emoji) => {
      setAdding(false);
      if (!shown.includes(emoji)) onChange([...shown, emoji]);
    }} />}
  </div>;
}

/** T-894: only on the web, as in Teams, and only in browsers that can tell. */
export function OutsideActivitySetting() {
  const { t } = useTranslation();
  const { message } = AntApp.useApp();
  const [on, setOn] = useState(outsideOn);
  if (!outsideSupported() || inDesktopApp()) return null;
  return <Form.Item label={t("settings.outsideActivity")} extra={t("settings.outsideActivityHelp")} htmlFor="bc-outside-activity">
    <Switch id="bc-outside-activity" checked={on} onChange={(value) => void setOutside(value).then((done) => {
      if (done) setOn(value); else void message.warning(t("settings.outsideActivityRefused"));
    })} />
  </Form.Item>;
}

/** The Windows app's own choices (T-586), shown only inside it: auto-start with Windows, kept by the app, not by the server. */
export function DesktopAppCard() {
  const { t } = useTranslation();
  const [starts, setStarts] = useState<boolean | null>(null);
  const [lockOff, setLockOff] = useState(offWhenLocked);
  useEffect(() => {
    const off = onHost((message) => { if (message.type === "startsWithWindows") setStarts(message.on); });
    askStartWithWindowsHost();
    return off;
  }, []);
  return <Card title={<h2 className="bc-card-title">{t("settings.desktopApp")}</h2>}>
    <Form.Item label={t("settings.startWithWindows")} htmlFor="bc-start-with-windows" extra={t("settings.startWithWindowsHelp")}>
      <Switch id="bc-start-with-windows" checked={starts === true} loading={starts === null} disabled={starts === null}
        onChange={(on) => { setStarts(on); startWithWindowsHost(on); }} />
    </Form.Item>
    {/* T-681: Settings > Privacy in Teams; kept by this device's app, applied at once. */}
    <Form.Item label={t("settings.lockOff")} htmlFor="bc-lock-off" extra={t("settings.lockOffHelp")}>
      <Switch id="bc-lock-off" checked={lockOff} onChange={(on) => {
        setLockOff(on);
        if (on) localStorage.setItem(LOCK_OFF_KEY, "on"); else localStorage.removeItem(LOCK_OFF_KEY);
      }} />
    </Form.Item>
  </Card>;
}

/** Where a channel opens, on this device (T-1046). */
function ChannelOpeningCard() {
  const { t } = useTranslation();
  const [value, setValue] = useState(channelOpening);
  return <Card title={<h2 className="bc-card-title">{t("settings.channelOpening")}</h2>}>
    <Form.Item extra={t("settings.channelOpeningHelp")}>
      <div role="radiogroup" aria-label={t("settings.channelOpening")}><Radio.Group value={value} onChange={(e) => { const chosen = e.target.value as ChannelOpening; setChannelOpening(chosen); setValue(chosen); }}
        options={(["auto", "lastRead", "newest"] as const).map((option) => ({ value: option, label: t(`settings.channelOpening_${option}`) }))} /></div>
    </Form.Item>
  </Card>;
}
