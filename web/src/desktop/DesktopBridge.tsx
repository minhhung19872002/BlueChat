import { useEffect } from "react";
import { useNavigate } from "react-router-dom";
import { onHost } from "./bridge";

/** In the desktop app: a `bluechat:` link or a clicked Windows notification opens its page here (no reload). */
export function DesktopBridge() {
  const navigate = useNavigate();
  useEffect(() => onHost((message) => { if (message.type === "navigate") navigate(message.path); }), [navigate]);
  return null;
}
