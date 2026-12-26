import { DownloadOutlined, EllipsisOutlined, LogoutOutlined, PushpinFilled, PushpinOutlined, SafetyOutlined, SettingOutlined, UserOutlined } from "@ant-design/icons";
import { Avatar, Dropdown, Tooltip, type MenuProps } from "antd";
import { useEffect, useRef, useState, type ReactNode, lazy, Suspense } from "react";
import { useAutoCollapse } from "./autoCollapse";
import { useTranslation } from "react-i18next";
import { NavLink, useNavigate } from "react-router-dom";
import { CallProvider } from "../media/CallProvider";
import { signOut } from "../auth/auth";
import { disconnectGateway } from "../realtime/gateway";
import { useSession } from "../store/session";
import { DesktopBridge } from "../desktop/DesktopBridge";
import { ActivityBadge } from "./ActivityBadge";
import { ChatBadge } from "./ChatBadge";
import { TeamsBadge } from "./TeamsBadge";
import { DownloadsButton } from "./DownloadsButton";
import { GlobalSearch, type GlobalSearchHandle } from "./GlobalSearch";
import { PresenceDot } from "../presence/PresenceDot";
import { usePersonPhoto } from "../presence/PersonPhoto";
import { PresenceHeartbeat } from "../presence/PresenceHeartbeat";
import { InAppNotifications } from "../notify/InAppNotifications";
import { MeetingReminders } from "../notify/MeetingReminders";
import { MeetingStartAlerts } from "../notify/MeetingStartAlerts";
import { MeetingJoinBar, joinBarShown } from "../notify/MeetingJoinBar";
import { useBannerStyle } from "../notify/bannerStyle";
import { AvailabilityAlerts } from "../notify/AvailabilityAlerts";
import { OrganisationMessageCard } from "../notify/OrganisationMessageCard";
import { isPopOutWindow, popOutNewChat } from "./popOut";
import { shareVoice, useSpeaks } from "./voice";
import { SETTABLE, WORK_LOCATIONS, chooseStatus, chooseWorkLocation, statusLabelKey, workLocationLabelKey } from "../presence/StatusMenu";
// The status message dialog (antd select, input, modal) loads when first opened (docs/00 D71).
const StatusMessageDialog = lazy(() => import("../presence/StatusMessageDialog").then((m) => ({ default: m.StatusMessageDialog })));
const PresenceSettingsDialog = lazy(() => import("../presence/PresenceSettingsDialog").then((m) => ({ default: m.PresenceSettingsDialog })));
import { Logo } from "./Logo";
// The shortcuts list (an antd table) loads when first opened, not with every page (docs/00 D71).
const ShortcutsDialog = lazy(() => import("./ShortcutsDialog").then((m) => ({ default: m.ShortcutsDialog })));
const HelpDialog = lazy(() => import("./HelpDialog").then((m) => ({ default: m.HelpDialog })));
const FeedbackDialog = lazy(() => import("./FeedbackDialog").then((m) => ({ default: m.FeedbackDialog })));
import { appBar, barFor, appForShortcut, type RailApp } from "./apps";
import { inDesktopApp, toggleKeepOnTopHost } from "../desktop/bridge";
import { useDesktopRelease } from "../api/desktopRelease";
import { useKeptOnTop } from "../desktop/keptOnTop";
import { focusToast, moveSection } from "./sections";
import { HistoryMenu } from "./HistoryMenu";
import { downloadDiagnostics } from "../diagnostics";
import { useFreshScroll } from "./useFreshScroll";
import { useNarrow } from "./useNarrow";
import { clearAppIcon, install, useAppIconBadge, useInstallable } from "./appIcon";
import { dropAllShared } from "../modules/share/shared";

/**
 * Collaboration-app navigation (spec §7.1): app rail on the inline-start side, list pane, content. On narrow screens
 * (PWA phone, 375 px) the rail becomes a bottom bar. Presentation is BlueChat's own.
 */
/** The shell's own shortcuts: Ctrl+. or Alt+/ the list of shortcuts, Ctrl+E the search box (spec 8.6), Ctrl+G straight to a chat or
 *  channel through /goto (T-407; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14: "Show keyboard shortcuts."
 *  Ctrl+Period (.) or Alt+/, "Go to a specific chat or channel." Ctrl+G) and Ctrl+, the settings. */
export function shellShortcut(e: Pick<KeyboardEvent, "ctrlKey" | "metaKey" | "shiftKey" | "altKey" | "key" | "code">, desktop = false): "shortcuts" | "help" | "search" | "goto" | "settings" | "feedback" | "diagnostics" | "keepOnTop" | "newChatWindow" | "nextSection" | "previousSection" | "toast" | null {
  const mod = e.ctrlKey || e.metaKey;
  // "Open Help." F1 in the desktop app, Ctrl+F1 in the web app (T-422); a browser keeps F1 for its own help.
  if (e.key === "F1" && !e.shiftKey && !e.altKey) return mod || desktop ? "help" : null;
  // "Move focus to toast." Ctrl+Alt+T (T-415).
  if (mod && e.altKey && !e.shiftKey && e.code === "KeyT") return "toast";
  // Ctrl+F6 and Ctrl+Shift+F6 (T-413): the next or previous part of the window.
  if (mod && !e.altKey && e.key === "F6") return e.shiftKey ? "previousSection" : "nextSection";
  // "Pin a window on top." Ctrl+Shift+T (T-410): only the desktop app has a window to pin.
  if (mod && e.shiftKey && !e.altKey && e.code === "KeyT") return "keepOnTop";
  // "Start a chat in a new window." Ctrl+Shift+N (T-451): the desktop app only, a browser keeps it for a private window.
  if (desktop && mod && e.shiftKey && !e.altKey && e.code === "KeyN") return "newChatWindow";
  // "Report a problem." Ctrl+Alt+Shift+R (T-409): the feedback form, which starts on "problem".
  if (mod && e.altKey && e.shiftKey && e.code === "KeyR") return "feedback";
  // "Download diagnostic logs." Ctrl+Alt+Shift+1 (T-461).
  if (mod && e.altKey && e.shiftKey && e.code === "Digit1") return "diagnostics";
  if (!mod && e.altKey && !e.shiftKey && e.code === "Slash") return "shortcuts";
  if (!mod || e.shiftKey || e.altKey) return null;
  if (e.key === ".") return "shortcuts";
  if (e.key.toLowerCase() === "e") return "search";
  if (e.code === "KeyG") return "goto";
  if (e.key === ",") return "settings";
  return null;
}

/** The join bar choice (T-687) as it is now: the settings page announces changes with "bc-join-bar". */
function useJoinBarShown() {
  const [shown, setShown] = useState(joinBarShown);
  useEffect(() => {
    const update = () => setShown(joinBarShown());
    window.addEventListener("bc-join-bar", update);
    window.addEventListener("storage", update);
    return () => { window.removeEventListener("bc-join-bar", update); window.removeEventListener("storage", update); };
  }, []);
  return shown;
}

export function AppShell({ children, preview = false }: { children: ReactNode; preview?: boolean }) {
  const { t } = useTranslation();
  const me = useSession((s) => s.me);
  // Combined chats and channels (T-015): the channels are in Chat, so Teams leaves the rail.
  const combined = useSession((s) => s.settings?.chatLayout) === "combined";
  const settings = useSession((s) => s.settings);
  const joinBar = useJoinBarShown();
  useAppIconBadge(!preview && me != null);
  const installable = useInstallable();
  useBannerStyle();
  // Notices come once, not from every popped-out window too (BUG-236).
  useEffect(() => preview ? undefined : shareVoice(), [preview]);
  const speaks = useSpeaks();
  const notices = !preview && me != null && (speaks || !isPopOutWindow());
  const appBarLabels = settings?.appBarLabels !== false;
  // Auto collapse (T-775): selecting an app folds the bar to its icons; pointing at the bar opens it again.
  const rail = useAutoCollapse(settings?.autoCollapseAppBar === true && appBarLabels);
  // The app bar as the app setup policy and my own pins make it (T-237); unpinned apps are under "More apps".
  const bar = appBar(me?.appSetup, settings ?? {});
  const shown = (a: RailApp) => !(combined && a.key === "teams");
  // On a phone the bar sits at the bottom with room for four apps and "More" (D137); the rest go under "More".
  const narrow = useNarrow();
  // The tip names an icon without its label; beside a label it only covered the top of the screen just opened.
  const labelled = narrow || (appBarLabels && !rail.collapsed);
  const { onBar, more } = barFor(bar.pinned.filter(shown), bar.more.filter(shown), narrow);
  const navigate = useNavigate();
  const main = useRef<HTMLElement>(null);
  useFreshScroll(main);
  const [shortcutsOpen, setShortcutsOpen] = useState(false);
  const [feedbackOpen, setFeedbackOpen] = useState(false);
  const [helpOpen, setHelpOpen] = useState(false);
  const feedbackAllowed = useRef(false);
  feedbackAllowed.current = me?.feedback !== false;
  const [messageOpen, setMessageOpen] = useState(false);
  const [presenceSettingsOpen, setPresenceSettingsOpen] = useState(false);
  const search = useRef<GlobalSearchHandle>(null);
  const isAdmin = me?.permissions.some((p) => p.startsWith("chat.admin.") || p.startsWith("chat.platform.")) ?? false;

  // The /shortcuts command of the chat composer (T-114).
  useEffect(() => {
    const open = () => setShortcutsOpen(true);
    // /goto from the composer carries on in the search box, where Microsoft's /goto works too.
    const goTo = () => search.current?.start("/goto ");
    // "Customize default reactions" from a reaction choice (T-428): Settings, at my quick reactions.
    const customize = () => {
      navigate("/settings#quick-reactions");
      let tries = 0;
      const find = () => {
        const section = document.getElementById("quick-reactions");
        // Settings may already be open at another of its parts (T-956).
        window.dispatchEvent(new Event("bc:settings-open"));
        if (section) { section.scrollIntoView?.({ block: "center" }); section.querySelector<HTMLElement>("button")?.focus(); }
        else if (++tries < 20) window.setTimeout(find, 100);
      };
      window.setTimeout(find, 50);
    };
    // A chat opened from outside the routes (T-838: Consult > Open chat from a call).
    const openChat = (event: Event) => { const id = (event as CustomEvent<string>).detail; if (id) navigate(`/chat?c=${id}`); };
    window.addEventListener("bc:open-chat", openChat);
    window.addEventListener("bc:open-shortcuts", open);
    window.addEventListener("bc:goto", goTo);
    window.addEventListener("bc:customize-reactions", customize);
    return () => {
      window.removeEventListener("bc:open-chat", openChat);
      window.removeEventListener("bc:open-shortcuts", open);
      window.removeEventListener("bc:goto", goTo);
      window.removeEventListener("bc:customize-reactions", customize);
    };
  }, [navigate]);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const action = shellShortcut(e, inDesktopApp());
      if (action === "feedback" && !feedbackAllowed.current) return;
      if (action === "keepOnTop" && !inDesktopApp()) return;
      if (action) {
        e.preventDefault();
        if (action === "shortcuts") setShortcutsOpen(true);
        else if (action === "help") setHelpOpen(true);
        else if (action === "search") search.current?.focus();
        else if (action === "goto") search.current?.start("/goto ");
        else if (action === "feedback") setFeedbackOpen(true);
        else if (action === "diagnostics") downloadDiagnostics();
        else if (action === "keepOnTop") toggleKeepOnTopHost();
        else if (action === "newChatWindow") popOutNewChat();
        else if (action === "nextSection" || action === "previousSection") moveSection(action === "nextSection" ? 1 : -1);
        else if (action === "toast") focusToast();
        else navigate("/settings");
        return;
      }
      const app = appForShortcut(e, inDesktopApp());
      if (app) {
        e.preventDefault();
        navigate(app.path);
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [navigate]);

  const keptOnTop = useKeptOnTop();
  const desktopRelease = useDesktopRelease();
  const menu: MenuProps["items"] = [
    {
      key: "status", label: t("presence.status"),
      children: [
        ...SETTABLE.map((status) => ({ key: `status-${status}`, label: t(statusLabelKey(status)), onClick: () => void chooseStatus(status) })),
        { key: "status-reset", label: t("presence.reset"), onClick: () => void chooseStatus(null) },
      ],
    },
    {
      // Where I work today (T-476): from the profile picture, as Microsoft describes it.
      key: "work-location", label: t("presence.workLocation"),
      children: [
        ...WORK_LOCATIONS.map((location) => ({ key: `work-${location}`, label: t(workLocationLabelKey(location)), onClick: () => void chooseWorkLocation(location) })),
        { key: "work-clear", label: t("presence.workClear"), onClick: () => void chooseWorkLocation(null) },
      ],
    },
    { key: "status-message", label: t("presence.setMessage"), onClick: () => setMessageOpen(true) },
    { key: "status-settings", label: t("presence.settings"), onClick: () => setPresenceSettingsOpen(true) },
    { type: "divider" },
    // The desktop app only (T-469): "Pin window on top" / "Unpin window", as Teams' "Settings and more".
    ...(inDesktopApp() ? [{ key: "keepOnTop", icon: keptOnTop ? <PushpinFilled /> : <PushpinOutlined />, label: t(keptOnTop ? "shell.unpinWindow" : "shell.pinWindow"),
      extra: "Ctrl+Shift+T", onClick: () => toggleKeepOnTopHost() }] : []),
    ...(desktopRelease ? [{ key: "get-desktop", icon: <DownloadOutlined />, label: t("settings.getDesktop"), onClick: () => window.location.assign(desktopRelease.url) }] : []),
    ...(installable ? [{ key: "install", icon: <DownloadOutlined />, label: t("install.title"), onClick: () => void install().catch(() => undefined) }] : []),
    { key: "settings", icon: <SettingOutlined />, label: t("shell.settings"), onClick: () => navigate("/settings") },
    ...(isAdmin ? [{ key: "admin", icon: <SafetyOutlined />, label: t("nav.admin"), onClick: () => navigate("/admin") }] : []),
    { key: "help", label: t("help.title"), extra: inDesktopApp() ? "F1" : "Ctrl+F1", onClick: () => setHelpOpen(true) },
    { key: "shortcuts", label: t("shell.shortcuts"), onClick: () => setShortcutsOpen(true) },
    { key: "diagnostics", label: t("shell.diagnostics"), extra: "Ctrl+Alt+Shift+1", onClick: () => downloadDiagnostics() },
    ...(me?.feedback !== false ? [{ key: "feedback", label: t("shell.feedback"), onClick: () => setFeedbackOpen(true) }] : []),
    { type: "divider" },
    {
      key: "signout",
      icon: <LogoutOutlined />,
      label: t("shell.signOut"),
      onClick: () => {
        // This browser stops getting the person's notifications before they leave (a shared computer must not show them).
        const cleared = Promise.all([import("../push/webPush").then((push) => push.disablePush()).catch(() => undefined),
          // Nor what the phone shared and was not used, nor a count on the icon (T-996). A browser that does not answer keeps nobody signed in.
          Promise.race([Promise.all([dropAllShared(), clearAppIcon()]).catch(() => undefined), new Promise((resolve) => window.setTimeout(resolve, 1500))])]);
        void cleared
          .finally(() => { void disconnectGateway().then(() => signOut()); });
      },
    },
  ];

  const myPhoto = usePersonPhoto(me?.userId, 96);
  const userButton = (
    <Dropdown menu={{ items: menu }} trigger={["click"]} placement="topLeft">
      <button type="button" className="bc-user-button" aria-label={t("shell.userMenu", { name: me?.displayName ?? "" })}>
        <span className="bc-presence-anchor"><Avatar size={32} src={myPhoto ?? undefined} icon={<UserOutlined />} className="bc-avatar" /><PresenceDot userId={me?.userId} /></span>
        <span className="bc-user-name">{me?.displayName}</span>
      </button>
    </Dropdown>
  );

  return (
    <div className={isPopOutWindow() ? "bc-shell is-popout" : "bc-shell"}>
      <a className="bc-skip" href="#bc-main">
        {t("shell.skipToContent")}
      </a>
      <header className="bc-topbar">
        <Logo />
        {!preview && <GlobalSearch ref={search} />}
        {/* Needs no server until something is downloaded: the preview shows it with sample downloads. */}
        <DownloadsButton />
        {keptOnTop && <Tooltip title={t("shell.unpinWindow")}>
          <button type="button" className="bc-topbar-pin" aria-label={t("shell.unpinWindow")} onClick={() => toggleKeepOnTopHost()}><PushpinFilled /></button>
        </Tooltip>}
        {!preview && userButton}
        {!preview && me && <PresenceHeartbeat />}
        {notices && <InAppNotifications />}
        {notices && !me.isGuest && settings.meetingStartNotifications !== false && <MeetingStartAlerts />}
        {notices && !me.isGuest && <MeetingReminders />}
        {notices && !me.isGuest && joinBar && <MeetingJoinBar />}
        {notices && <AvailabilityAlerts />}
        {!preview && me && !me.isGuest && !isPopOutWindow() && <OrganisationMessageCard />}
        {!preview && <DesktopBridge />}
        {!preview && messageOpen && <Suspense fallback={null}><StatusMessageDialog open onClose={() => setMessageOpen(false)} /></Suspense>}
        {!preview && presenceSettingsOpen && <Suspense fallback={null}><PresenceSettingsDialog onClose={() => setPresenceSettingsOpen(false)} /></Suspense>}
      </header>
      <nav className={!appBarLabels || rail.collapsed ? "bc-rail bc-rail-icons" : "bc-rail"} aria-label={t("nav.label")}
        onClick={rail.onClick} onMouseEnter={rail.onMouseEnter}>
        <div className="bc-rail-logo">
          <Logo compact />
        </div>
        <ul className="bc-rail-apps">
          {onBar.map((a) => (
            <li key={a.key}>
              <Tooltip title={labelled ? undefined : t(`nav.${a.key}`)} placement="right">
                <NavLink to={a.path} className={({ isActive }) => (isActive ? "bc-rail-link active" : "bc-rail-link")}>
                  <span className="bc-rail-icon" aria-hidden="true">
                    {a.icon}
                  </span>
                  <span className="bc-rail-label">{t(`nav.${a.key}`)}</span>
                  {a.key === "activity" && <ActivityBadge />}
                  {a.key === "chat" && !preview && <ChatBadge />}
                  {a.key === "teams" && !preview && <TeamsBadge />}
                </NavLink>
              </Tooltip>
            </li>
          ))}
          {more.length > 0 && <li>
            <Dropdown trigger={["click"]} placement="topRight"
              menu={{ items: more.map((a) => ({ key: a.key, icon: a.icon, label: t(`nav.${a.key}`), onClick: () => navigate(a.path) })) }}>
              <button type="button" className="bc-rail-link" aria-label={t("nav.more")}>
                <span className="bc-rail-icon" aria-hidden="true"><EllipsisOutlined /></span>
                <span className="bc-rail-label">{t("nav.moreShort")}</span>
              </button>
            </Dropdown>
          </li>}
        </ul>
        {!preview && <div className="bc-rail-user">{userButton}</div>}
      </nav>
      <main id="bc-main" className="bc-main" tabIndex={-1} ref={main}>
        {preview ? children : <CallProvider me={me?.userId}>{children}</CallProvider>}
      </main>
      {shortcutsOpen && <Suspense fallback={null}><ShortcutsDialog open onClose={() => setShortcutsOpen(false)} /></Suspense>}
      <HistoryMenu />
      {helpOpen && <Suspense fallback={null}><HelpDialog onClose={() => setHelpOpen(false)} onShortcuts={() => setShortcutsOpen(true)}
        onFeedback={me?.feedback !== false ? () => setFeedbackOpen(true) : undefined} /></Suspense>}
      {feedbackOpen && <Suspense fallback={null}><FeedbackDialog onClose={() => setFeedbackOpen(false)} /></Suspense>}
    </div>
  );
}
