import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import App from "./App";
import "./i18n";
import "./styles.css";
import { startDiagnostics } from "./diagnostics";
import { applyEfficiency } from "./media/efficiency";
import { inDesktopApp } from "./desktop/bridge";
import { watchInstall } from "./layout/appIcon";
import { dropOldShared } from "./modules/share/shared";
import { startIconTips } from "./layout/iconTips";
import { takeMeetingSecret } from "./modules/calendar/meetingSecret";
import { markTappedMessage } from "./layout/tappedMessage";

takeMeetingSecret();

applyEfficiency();

startDiagnostics();

markTappedMessage(document);
startIconTips();

watchInstall();
// Takes what the phone shares into BlueChat, and shows notifications once they are turned on (T-996). The desktop app has no share sheet.
if ("serviceWorker" in navigator && !inDesktopApp()) void navigator.serviceWorker.register("/sw.js").catch(() => undefined);
void dropOldShared().catch(() => undefined);

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <App />
  </StrictMode>,
);
