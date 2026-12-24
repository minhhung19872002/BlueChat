import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import App from "./App";
import "./i18n";
import "./styles.css";
import { startDiagnostics } from "./diagnostics";
import { applyEfficiency } from "./media/efficiency";
import { markTappedMessage } from "./layout/tappedMessage";

applyEfficiency();

startDiagnostics();

markTappedMessage(document);

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <App />
  </StrictMode>,
);
