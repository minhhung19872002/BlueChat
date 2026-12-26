// Development-only visual preview. Vite's production build has only index.html as an entry point.
import { markTappedMessage } from "../src/layout/tappedMessage";
import { App as AntApp, ConfigProvider } from "antd";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { createRoot } from "react-dom/client";
import { useTranslation } from "react-i18next";
import { MemoryRouter, Navigate, NavLink, Route, Routes } from "react-router-dom";
import { defaultSettings, type ThemeName, type UserSettings } from "../src/api/types";
import i18n, { applyLanguage } from "../src/i18n";
import { AppShell } from "../src/layout/AppShell";
import { EmptyModule } from "../src/layout/EmptyModule";
import { railApps } from "../src/layout/apps";
import { antdTheme, applyAppearance } from "../src/theme/tokens";
import { resolveTheme } from "../src/theme/systemTheme";
import { ChatPreview } from "./ChatPreview";
import { Scheduler } from "../src/modules/calendar/Scheduler";
import { ActivityPreview } from "./ActivityPreview";
import { FilesPreview } from "./FilesPreview";
import { TeamsPreview } from "./TeamsPreview";
import { CallPreview } from "./CallPreview";
import { LabCall } from "./LabCall";
import { RegistrationsDialog } from "../src/modules/webinars/RegistrationsDialog";
import type { Meeting } from "../src/api/meetings";
import "../src/media/calls.css";
import { CalendarWorkspace } from "../src/modules/calendar/CalendarWorkspace";
import SettingsPage from "../src/modules/settings/SettingsPage";
import { GuestMeetPage } from "../src/modules/guest/GuestMeetPage";
import RecordingPage from "../src/modules/recordings/RecordingPage";
import { loadConfig } from "../src/config";
import type { ChatMessageView } from "../src/modules/chat/ChatWorkspace";
import { useSession } from "../src/store/session";
import "../src/styles.css";
import "./preview.css";
import { useDownloads } from "../src/store/downloads";

void i18n.changeLanguage("vi");
useSession.getState().setSettings({ ...defaultSettings, language: "vi" });
const queryClient = new QueryClient();
const savePreviewSettings = async (settings: UserSettings) => settings;

function Preview() {
  const { t } = useTranslation();
  const settings = useSession((session) => session.settings);
  const setSettings = useSession((session) => session.setSettings);
  const [messages, setMessages] = useState<ChatMessageView[]>([
    { id: "welcome", author: "Bạn", text: "Chào mừng bạn đến với không gian trò chuyện của BlueChat.", files: [], own: true },
    { id: "added", author: "", text: "Bạn đã thêm Minh vào chat.", files: [], own: false, system: true },
    { id: "plan", author: "Minh", authorId: "minh", text: "Mình gửi kế hoạch tuần sau nhé.", files: [], own: false, edited: true, reactions: [{ emoji: "👍", count: 2, mine: true, people: ["Bạn", "Lan"] }, { emoji: "🎉", count: 1, mine: false, people: ["Lan"] }] },
    { id: "answer", author: "Bạn", text: "Cảm ơn, mình xem trong hôm nay.", files: [], own: true, quote: { author: "Minh", text: "Mình gửi kế hoạch tuần sau nhé.", deleted: false } },
    { id: "gone", author: "Minh", text: "", files: [], own: false, deleted: true },
    { id: "card", author: "Bạn", via: "CI", text: "Build 42 failed", files: [], own: false, card: {
      type: "AdaptiveCard", version: "1.5", body: [
        { type: "TextBlock", text: "Bản dựng **42** lỗi", size: "large", weight: "bolder", color: "attention" },
        { type: "FactSet", facts: [{ title: "Nhánh", value: "main" }, { title: "Thời gian", value: "4 phút 12 giây" }] },
        { type: "TextBlock", id: "log", text: "- Bước test lỗi\n- 3 test hỏng", isVisible: false, wrap: true },
      ], actions: [
        { type: "Action.OpenUrl", title: "Mở bản dựng", url: "https://ci.example.test/42" },
        { type: "Action.ToggleVisibility", title: "Chi tiết", targetElements: ["log"] },
      ] } },
  ]);
  useEffect(() => {
    applyAppearance(resolveTheme(settings.theme), settings.density, settings.fontScale);
    void applyLanguage(settings.language);
  }, [settings]);
  return (
    <ConfigProvider theme={antdTheme(resolveTheme(settings.theme), settings.density)}>
      <AntApp className="bc-root"><QueryClientProvider client={queryClient}><MemoryRouter initialEntries={["/chat"]}>
      <div className="preview-layout">
        <header className="preview-bar">
          <span><strong>{t("preview.title")}</strong> · {t("preview.offline")}</span>
          <NavLink to="/settings">{t("nav.settings")}</NavLink>
          <label>
            {t("settings.theme")}
            <select value={settings.theme} onChange={(event) => setSettings({ ...settings, theme: event.target.value as ThemeName })}>
              <option value="light">{t("settings.themeLight")}</option>
              <option value="dark">{t("settings.themeDark")}</option>
              <option value="contrast">{t("settings.themeContrast")}</option>
            </select>
          </label>
        </header>
          <AppShell preview>
            <Routes>
              {railApps.map((app) => <Route key={app.key} path={app.path} element={app.key === "activity" ? <ActivityPreview /> : app.key === "chat" ? <ChatPreview messages={messages} onMessage={(message) => setMessages((current) => [...current, message])} /> : app.key === "teams" ? <TeamsPreview /> : app.key === "calendar" ? <CalendarWorkspace /> : app.key === "files" ? <FilesPreview /> : <EmptyModule module={app.key} />} />)}
              <Route path="/settings" element={<SettingsPage saveSettings={savePreviewSettings} />} />
              <Route path="*" element={<Navigate to="/chat" replace />} />
            </Routes>
          </AppShell>
      </div>
      </MemoryRouter></QueryClientProvider></AntApp>
    </ConfigProvider>
  );
}

/** The recording player against whatever /api answers (tests/phase0/record-browsers.mjs serves a real recording). */
function RecordingPreview({ id }: { id: string }) {
  const [ready, setReady] = useState(false);
  useEffect(() => { void loadConfig().then(() => setReady(true)); }, []);
  return ready ? <QueryClientProvider client={queryClient}><MemoryRouter initialEntries={[`/recordings/${id}`]}>
    <Routes><Route path="/recordings/:id" element={<RecordingPage />} /></Routes></MemoryRouter></QueryClientProvider> : null;
}

// Sample downloads for the download manager in the top bar (T-323).
useDownloads.setState({ entries: [
  { id: "d1", fileId: "f1", name: "ke-hoach-quy.pdf", startedAt: Date.now() - 60_000, state: "done" },
  { id: "d2", fileId: "f2", name: "bao-cao-thang-11.xlsx", startedAt: Date.now() - 30_000, state: "failed" },
  { id: "d3", fileId: "f3", name: "anh-su-kien.zip", startedAt: Date.now() - 5_000, state: "downloading" },
] });
// The scheduler of a new meeting with sample availability (T-347).
const sampleBusy = (userIds: string[]) => Promise.resolve(userIds.map((userId, index) => ({ userId, timeZone: ["Asia/Ho_Chi_Minh", "Europe/Paris", "America/Los_Angeles"][index], busy: index === 0 ? [] : [
  { startAt: `2027-03-01T0${index + 1}:00:00Z`, endAt: `2027-03-01T0${index + 2}:30:00Z`, kind: 0 },
  { startAt: "2027-03-01T07:00:00Z", endAt: "2027-03-01T07:30:00Z", kind: index % 2 },
] })));
function SchedulerPreview() {
  const [time, setTime] = useState("09:00");
  useEffect(() => applyAppearance(resolveTheme(defaultSettings.theme), defaultSettings.density, defaultSettings.fontScale), []);
  return <div style={{ padding: 24, maxWidth: 760 }} className="bc-meeting-dialog"><Scheduler date="2027-03-01" timeZone="Asia/Ho_Chi_Minh" time={time} minutes={60}
    onPick={setTime} load={sampleBusy} outside={["guest@partner.test"]} repeats people={[{ userId: "me", label: "Bạn", self: true }, { userId: "an", label: "An Nguyễn" }, { userId: "binh", label: "Bình Trần" }]} /></div>;
}
const callQueries = new QueryClient();
/** The call screen with the app's colours on the page, as the app sets them (marks use the theme's pens, T-366). */
function ThemedCallPreview() {
  useEffect(() => applyAppearance(resolveTheme(defaultSettings.theme), defaultSettings.density, defaultSettings.fontScale), []);
  return <QueryClientProvider client={callQueries}><CallPreview /></QueryClientProvider>;
}
/** A webinar's registrations dialog with sample data (T-649–T-655), everything it reads already in the query cache. */
const webinarQueries = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity, retry: false } } });
webinarQueries.setQueryData(["webinar-settings", "w1"], { public: true, capacity: 100, requireApproval: true, waitlist: true, registrationOpen: true,
  questions: [{ id: "job", label: "", required: true, preset: "jobTitle" }, { id: "size", label: "Quy mô nhóm", required: false, kind: "choice", choices: ["1-10", "11-50"] }],
  registrationStartsAt: "2027-02-20T01:00:00Z", registrationEndsAt: "2027-02-28T10:00:00Z", reminderHours: 48, recordingId: "rec-1" });
webinarQueries.setQueryData(["webinar-registrations", "w1"], [
  { id: "r1", name: "An Nguyễn", email: "an@example.test", status: 0, registeredAt: "2027-02-21T02:00:00Z", answers: { job: "Kỹ sư", size: "11-50" }, attendedSeconds: null },
  { id: "r2", name: "Bình Trần", email: "binh@example.test", status: 1, registeredAt: "2027-02-22T03:00:00Z", answers: { job: "Quản lý" }, attendedSeconds: null },
]);
webinarQueries.setQueryData(["recap", "w1"], { recordings: [{ id: "rec-1", callId: "c1", status: 2, startedAt: "2027-03-01T02:00:00Z", durationMs: 3_540_000, expiresAt: null }] });
webinarQueries.setQueryData(["webinar-mails", "w1"], { reminder: { subject: "Hẹn gặp bạn ngày mai", body: "Chuẩn bị câu hỏi nhé." } });
function WebinarPreview() {
  useEffect(() => { applyAppearance(resolveTheme(defaultSettings.theme), defaultSettings.density, defaultSettings.fontScale); void applyLanguage("vi"); }, []);
  return <QueryClientProvider client={webinarQueries}><RegistrationsDialog onClose={() => undefined} meeting={{ id: "w1", title: "Ra mắt sản phẩm",
    joinCode: "123456789012", startAt: "2027-03-01T02:00:00Z", endAt: "2027-03-01T03:00:00Z" } as Meeting} /></QueryClientProvider>;
}
/** The guest page (BUG-335); its API is answered by tests/phase0/web-nodevices-lab.mjs. */
function GuestPreview() {
  const [ready, setReady] = useState(false);
  useEffect(() => {
    applyAppearance(resolveTheme(defaultSettings.theme), defaultSettings.density, defaultSettings.fontScale);
    void loadConfig().then(() => setReady(true));
  }, []);
  return ready ? <QueryClientProvider client={callQueries}><MemoryRouter initialEntries={["/meet/123456789012"]}><Routes>
    <Route path="/meet/:code" element={<GuestMeetPage onSignIn={() => undefined} />} /></Routes></MemoryRouter></QueryClientProvider> : null;
}
const recordingId = new URLSearchParams(window.location.search).get("recording");
markTappedMessage(document);
createRoot(document.getElementById("root")!).render(recordingId ? <RecordingPreview id={recordingId} />
  : new URLSearchParams(window.location.search).has("lab") ? <LabCall />
  : new URLSearchParams(window.location.search).has("guest") ? <GuestPreview />
  : new URLSearchParams(window.location.search).has("scheduler") ? <SchedulerPreview />
  : new URLSearchParams(window.location.search).has("webinar") ? <WebinarPreview />
  : new URLSearchParams(window.location.search).has("call") ? <ThemedCallPreview /> : <Preview />);
