// Development-only visual preview. Vite's production build has only index.html as an entry point.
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
import { ChatPreview } from "./ChatPreview";
import { ActivityPreview } from "./ActivityPreview";
import { FilesPreview } from "./FilesPreview";
import { TeamsPreview } from "./TeamsPreview";
import { CallPreview } from "./CallPreview";
import { LabCall } from "./LabCall";
import "../src/media/calls.css";
import { CalendarWorkspace } from "../src/modules/calendar/CalendarWorkspace";
import SettingsPage from "../src/modules/settings/SettingsPage";
import RecordingPage from "../src/modules/recordings/RecordingPage";
import { loadConfig } from "../src/config";
import type { ChatMessageView } from "../src/modules/chat/ChatWorkspace";
import { useSession } from "../src/store/session";
import "../src/styles.css";
import "./preview.css";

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
    { id: "plan", author: "Minh", text: "Mình gửi kế hoạch tuần sau nhé.", files: [], own: false, edited: true, reactions: [{ emoji: "👍", count: 2, mine: true }, { emoji: "🎉", count: 1, mine: false }] },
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
    applyAppearance(settings.theme, settings.density, settings.fontScale);
    void applyLanguage(settings.language);
  }, [settings]);
  return (
    <ConfigProvider theme={antdTheme(settings.theme, settings.density)}>
      <AntApp className="bc-root"><QueryClientProvider client={queryClient}><MemoryRouter initialEntries={["/chat"]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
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

const recordingId = new URLSearchParams(window.location.search).get("recording");
createRoot(document.getElementById("root")!).render(recordingId ? <RecordingPreview id={recordingId} />
  : new URLSearchParams(window.location.search).has("lab") ? <LabCall />
  : new URLSearchParams(window.location.search).has("call") ? <CallPreview /> : <Preview />);
