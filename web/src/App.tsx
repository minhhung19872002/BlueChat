import { useResolvedTheme } from "./theme/systemTheme";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { App as AntApp, ConfigProvider } from "antd";
import enUS from "antd/locale/en_US";
import viVN from "antd/locale/vi_VN";
import { lazy, Suspense, useCallback, useEffect, useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { BrowserRouter, Navigate, Route, Routes } from "react-router-dom";
import { ApiError, api, setUnauthenticatedHandler } from "./api/client";
import type { UserSettings } from "./api/types";
import { currentUser, SessionRefused } from "./api/session";
import { isBlueIdConfigured, loadConfig, type RuntimeConfig } from "./config";
import { applyLanguage, directionOf } from "./i18n";
import { clearAppIcon } from "./layout/appIcon";
import { AppShell } from "./layout/AppShell";
import { LinkedPage } from "./modules/LinkedPage";
import { ErrorPage, Loading, NotConfiguredPage, SignInPage } from "./pages/Pages";
import { ConnectionNotice } from "./realtime/ConnectionNotice";
import { connectGateway, onEvent } from "./realtime/gateway";
import { useSession } from "./store/session";
import { antdTheme, applyAppearance } from "./theme/tokens";

const ActivityPage = lazy(() => import("./modules/activity/ActivityPage"));
const ChatPage = lazy(() => import("./modules/chat/ChatPage"));
const TeamsPage = lazy(() => import("./modules/teams/TeamsPage"));
const CalendarPage = lazy(() => import("./modules/calendar/CalendarPage"));
const MeetingNotesPage = lazy(() => import("./modules/calendar/MeetingNotesPage"));
const MeetingRecapPage = lazy(() => import("./modules/calendar/MeetingRecapPage"));
const CallsPage = lazy(() => import("./modules/calls/CallsPage"));
const EventsPage = lazy(() => import("./modules/events/EventsPage"));
const MeetPage = lazy(() => import("./modules/calendar/MeetPage"));
const RecordingPage = lazy(() => import("./modules/recordings/RecordingPage"));
const PresenterJoin = lazy(() => import("./modules/webinars/PresenterJoin").then((m) => ({ default: m.PresenterJoin })));
const WebinarPage = lazy(() => import("./modules/webinars/WebinarPage").then((m) => ({ default: m.WebinarPage })));
const WebinarRecording = lazy(() => import("./modules/webinars/WebinarRecording").then((m) => ({ default: m.WebinarRecording })));
const GuestMeetPage = lazy(() => import("./modules/guest/GuestMeetPage").then((m) => ({ default: m.GuestMeetPage })));
const FilesPage = lazy(() => import("./modules/files/FilesPage"));
const AppsPage = lazy(() => import("./modules/apps/AppsPage"));
const SettingsPage = lazy(() => import("./modules/settings/SettingsPage"));
const AdminPage = lazy(() => import("./modules/admin/AdminPage"));
const SharePage = lazy(() => import("./modules/share/SharePage"));
const SearchPage = lazy(() => import("./modules/search/SearchPage"));

const queryClient = new QueryClient({ defaultOptions: { queries: { retry: 1, refetchOnWindowFocus: false } } });

type Phase =
  | { kind: "loading" }
  | { kind: "configError" }
  | { kind: "notConfigured" }
  | { kind: "signedOut"; sessionEnded: boolean; failed?: boolean }
  | { kind: "ready" }
  | { kind: "error"; message: string; again: boolean };

/** Notices opened from outside the page's tree (notification.open, message.error) wear the chosen theme too: they stayed white on dark (BUG-203). */
function NoticeTheme({ children }: { children: ReactNode }) {
  const { i18n } = useTranslation();
  const settings = useSession((state) => state.settings);
  return <ConfigProvider theme={antdTheme(useResolvedTheme(settings.theme), settings.density)} direction={directionOf(i18n.language)}>{children}</ConfigProvider>;
}
ConfigProvider.config({ holderRender: (children) => <NoticeTheme>{children}</NoticeTheme> });

export default function App() {
  const { t, i18n } = useTranslation();
  const [phase, setPhase] = useState<Phase>({ kind: "loading" });
  const settings = useSession((s) => s.settings);
  const setMe = useSession((s) => s.setMe);
  const setSettings = useSession((s) => s.setSettings);

  const enterApp = useCallback(async () => {
    try {
      const me = await api.me();
      setMe(me);
      setPhase({ kind: "ready" });
      void connectGateway();
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) return; // handler below shows the sign-in page
      setPhase({ kind: "error", message: e instanceof ApiError && e.title ? e.title : t("error.generic"), again: !(e instanceof ApiError) || e.status >= 500 });
    }
  }, [setMe, t]);

  useEffect(() => {
    setUnauthenticatedHandler(() => setPhase({ kind: "signedOut", sessionEnded: true }));
    const off = onEvent((e) => {
      if (e.type === "settings.changed") setSettings(e.payload as UserSettings);
    });
    void (async () => {
      let cfg: RuntimeConfig;
      try {
        cfg = await loadConfig();
      } catch {
        setPhase({ kind: "configError" });
        return;
      }
      if (!isBlueIdConfigured(cfg)) {
        setPhase({ kind: "notConfigured" });
        return;
      }
      // The API sends the browser back here with ?signin=failed when BlueID's answer was refused.
      const failed = new URLSearchParams(window.location.search).get("signin") === "failed";
      if (failed) window.history.replaceState(null, "", "/");
      try {
        if (await currentUser()) await enterApp();
        else setPhase({ kind: "signedOut", sessionEnded: false, failed });
      } catch (e) {
        setPhase({ kind: "error", message: e instanceof SessionRefused && e.title ? e.title : t("error.generic"), again: !(e instanceof SessionRefused) });
      }
    })();
    return off;
  }, [enterApp, setSettings, t]);

  // The server was not up yet, or is being updated: the page tries again by itself, as nobody may be looking (the desktop app starts hidden
  // with Windows, BUG-181). What the server refused is an answer and stays.
  const again = phase.kind === "configError" || (phase.kind === "error" && phase.again);
  useEffect(() => {
    if (!again) return;
    const timer = window.setTimeout(() => window.location.reload(), 10_000 + Math.random() * 10_000);
    return () => window.clearTimeout(timer);
  }, [again]);

  // The installed app's icon counts nothing for nobody (T-996).
  const signedOut = phase.kind === "signedOut";
  useEffect(() => { if (signedOut) void clearAppIcon(); }, [signedOut]);

  // "system" follows the operating system's dark mode and high contrast as they change (T-729).
  const theme = useResolvedTheme(settings.theme);
  // Appearance and language follow the settings everywhere, including live updates from other sessions.
  useEffect(() => {
    applyAppearance(theme, settings.density, settings.fontScale);
    void applyLanguage(settings.language);
  }, [settings, theme]);

  const direction = directionOf(i18n.language);
  return (
    <ConfigProvider
      theme={antdTheme(theme, settings.density)}
      direction={direction}
      locale={i18n.language === "vi" ? viVN : enUS}
    >
      <AntApp className="bc-root">
        <QueryClientProvider client={queryClient}>
          <BrowserRouter>
            <Body phase={phase} />
          </BrowserRouter>
        </QueryClientProvider>
      </AntApp>
    </ConfigProvider>
  );
}

function GuestOrSignIn({ sessionEnded, failed }: { sessionEnded: boolean; failed?: boolean }) {
  const [signingIn, setSigningIn] = useState(false);
  return signingIn ? <SignInPage sessionEnded={sessionEnded} failed={failed} />
    : <Suspense fallback={<Loading />}><GuestMeetPage onSignIn={() => setSigningIn(true)} /></Suspense>;
}

/** A webinar's page without an account: register for a public one, join from one's own link, or sign in (T-185). */
function WebinarOrSignIn({ sessionEnded, failed }: { sessionEnded: boolean; failed?: boolean }) {
  const [signingIn, setSigningIn] = useState(false);
  return signingIn ? <SignInPage sessionEnded={sessionEnded} failed={failed} />
    : <Suspense fallback={<Loading />}><WebinarPage signedIn={false} onSignIn={() => setSigningIn(true)} /></Suspense>;
}

function Body({ phase }: { phase: Phase }) {
  const { t } = useTranslation();
  switch (phase.kind) {
    case "loading":
      return <Loading />;
    case "configError":
      return <ErrorPage message={t("error.configMissing")} onRetry={() => window.location.reload()} />;
    case "notConfigured":
      return <NotConfiguredPage />;
    case "signedOut":
      // A meeting link opened without an account: join as a guest by name, or sign in (T-178).
      return <Routes>
        <Route path="/meet/:code" element={<GuestOrSignIn sessionEnded={phase.sessionEnded} failed={phase.failed} />} />
        <Route path="/webinar/:code" element={<WebinarOrSignIn sessionEnded={phase.sessionEnded} failed={phase.failed} />} />
        <Route path="/presenter/:code" element={<Suspense fallback={<Loading />}><PresenterJoin /></Suspense>} />
        <Route path="/webinar/:code/recording" element={<Suspense fallback={<Loading />}><WebinarRecording /></Suspense>} />
        <Route path="*" element={<SignInPage sessionEnded={phase.sessionEnded} failed={phase.failed} />} />
      </Routes>;
    case "error":
      return <ErrorPage message={phase.message} onRetry={() => window.location.reload()} />;
    case "ready":
      return (
        <AppShell>
          <ConnectionNotice />
          <Suspense fallback={<Loading />}>
            <Routes>
              <Route path="/" element={<Navigate to="/activity" replace />} />
              <Route path="/activity" element={<ActivityPage />} />
              <Route path="/chat" element={<LinkedPage><ChatPage /></LinkedPage>} />
              <Route path="/teams" element={<LinkedPage><TeamsPage /></LinkedPage>} />
              <Route path="/calendar" element={<CalendarPage />} />
              <Route path="/meet/:code" element={<MeetPage />} />
              <Route path="/webinar/:code" element={<WebinarPage signedIn onSignIn={() => undefined} />} />
              <Route path="/presenter/:code" element={<PresenterJoin />} />
              <Route path="/webinar/:code/recording" element={<WebinarRecording />} />
              <Route path="/recordings/:id" element={<RecordingPage />} />
              <Route path="/meeting-notes/:id" element={<MeetingNotesPage />} />
              <Route path="/meeting-recap/:id" element={<MeetingRecapPage />} />
              <Route path="/calls" element={<CallsPage />} />
              <Route path="/events" element={<EventsPage />} />
              <Route path="/files" element={<FilesPage />} />
              <Route path="/apps" element={<AppsPage />} />
              <Route path="/settings" element={<SettingsPage />} />
              <Route path="/admin" element={<AdminPage />} />
              <Route path="/share" element={<SharePage />} />
              <Route path="/search" element={<SearchPage />} />
              <Route path="*" element={<Navigate to="/activity" replace />} />
            </Routes>
          </Suspense>
        </AppShell>
      );
  }
}
