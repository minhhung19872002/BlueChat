import { useEffect, useRef } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import { appAllows, appsApi, type AppTabInfo } from "../../api/apps";
import "./AppTabFrame.css";

/** What a tab's page may read about where it is shown (BlueChat's own ids; the person's identity comes with the token). */
export interface AppTabContext {
  user: { displayName: string; loginHint: string | null };
  tenant: { name: string };
  team?: { id: string; name: string };
  channel?: { id: string; name: string };
  /** A tab of a chat: the chat's id and title. */
  chat?: { id: string; name: string };
}

/**
 * A tab of one of the organisation's apps (T-086, T-213, D87): its page framed with a sandbox, and the bridge its page talks to
 * through the tab SDK (/sdk/bluechat-tabs.js). Only this frame is answered, and only while its page is on the content's host or
 * one of the app's valid domains over https; answers go to that origin alone. getAuthToken trades the person's token at BlueID
 * for the app's API (contract 9.1); the server keeps it until shortly before it expires.
 */
export function AppTabFrame({ name, app, context }: { name: string; app: AppTabInfo; context: AppTabContext }) {
  const { t, i18n } = useTranslation();
  const frame = useRef<HTMLIFrameElement>(null);
  const latest = useRef({ app, context, locale: i18n.language });
  latest.current = { app, context, locale: i18n.language };
  /** The page's origin once it asked to hear of theme changes (Teams: "registerOnThemeChangeHandler"). */
  const themeWatcher = useRef<string | null>(null);
  const currentTheme = () => document.documentElement.dataset.theme ?? "light";

  useEffect(() => {
    const listen = (event: MessageEvent) => {
      const source = frame.current?.contentWindow;
      if (!source || event.source !== source) return;
      const data = event.data as { bluechat?: unknown; id?: unknown; method?: unknown } | null;
      if (!data || data.bluechat !== 1 || typeof data.id !== "number") return;
      let origin: URL;
      try { origin = new URL(event.origin); } catch { return; }
      const { app: current, context: where, locale } = latest.current;
      // A page the app does not list (navigated away, or framed something else) gets no answer at all.
      if (origin.protocol !== "https:" || !appAllows(origin.host, current.contentUrl, current.validDomains)) return;
      const reply = (body: { result?: unknown; error?: { code: string; message: string } }) =>
        source.postMessage({ bluechat: 1, id: data.id, ...body }, event.origin);
      if (data.method === "getContext") {
        reply({ result: { ...where, app: { id: current.id, name: current.name }, locale,
          theme: document.documentElement.dataset.theme ?? "light" } });
      } else if (data.method === "onThemeChange") {
        themeWatcher.current = event.origin;
        reply({ result: { theme: currentTheme() } });
      } else if (data.method === "getAuthToken") {
        appsApi.token(current.id)
          .then((token) => reply({ result: { token: token.accessToken, expiresAt: token.expiresAt } }))
          .catch((failure: unknown) => reply({ error: { code: failure instanceof ApiError && failure.code ? failure.code : "app_sso_denied",
            message: failure instanceof Error ? failure.message : "" } }));
      } else {
        reply({ error: { code: "method_unknown", message: String(data.method) } });
      }
    };
    window.addEventListener("message", listen);
    // The theme changes (in settings, or the system's): a page that asked hears it, at its origin, while the app still lists it.
    let shown = currentTheme();
    const observer = new MutationObserver(() => {
      const theme = currentTheme();
      const origin = themeWatcher.current;
      const target = frame.current?.contentWindow;
      if (theme === shown) return;
      shown = theme;
      if (!origin || !target) return;
      const { app: current } = latest.current;
      if (!appAllows(new URL(origin).host, current.contentUrl, current.validDomains)) return;
      target.postMessage({ bluechat: 1, event: "themeChange", theme }, origin);
    });
    observer.observe(document.documentElement, { attributes: true, attributeFilter: ["data-theme"] });
    return () => { window.removeEventListener("message", listen); observer.disconnect(); };
  }, []);

  return <iframe ref={frame} className="bc-app-tab" title={t("apps.tabFrame", { name })} src={app.contentUrl}
    sandbox="allow-scripts allow-same-origin allow-forms allow-popups allow-popups-to-escape-sandbox allow-downloads"
    allow="clipboard-write" referrerPolicy="strict-origin-when-cross-origin" />;
}
