import { ApiOutlined, AppstoreAddOutlined, ArrowLeftOutlined, BarChartOutlined, GlobalOutlined, SendOutlined } from "@ant-design/icons";
import { Typography } from "antd";
import { useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { useSession } from "../../store/session";
import { BUILT_IN_APPS, type BuiltInApp } from "./appAccess";
import { MyAppSubmissions } from "./MyAppSubmissions";

/** One empty list: a selector returning a new [] each time would re-render without end once the session is gone. */
const NONE: string[] = [];

const ICONS: Record<BuiltInApp, ReactNode> = {
  incomingWebhook: <ApiOutlined />, outgoingWebhook: <SendOutlined />, website: <GlobalOutlined />, polls: <BarChartOutlined />,
};

/**
 * Apps: the apps BlueChat comes with, what each does and where to find it, and whether the organisation's app permission
 * policy blocks it for this person (T-237, docs/00 D73); and, when the app setup policy allows it, the custom apps they send for
 * approval (T-214).
 */
export default function AppsPage() {
  const { t } = useTranslation();
  const blocked = useSession((s) => s.me?.blockedApps ?? NONE);
  const upload = useSession((s) => s.me?.appSetup?.uploadCustomApps ?? false);
  const [selected, setSelected] = useState<BuiltInApp | "custom">(BUILT_IN_APPS[0]);
  // On a phone the list and the chosen app take turns (BUG-143); wider, both show.
  const [open, setOpen] = useState(false);
  const choose = (app: BuiltInApp | "custom") => { setSelected(app); setOpen(true); };
  const isBlocked = (app: BuiltInApp) => blocked.includes(app);
  return (
    <div className={`bc-module bc-apps-page${open ? " bc-apps-detail-open" : ""}`}>
      <section className="bc-list" aria-label={t("shell.list", { app: t("nav.apps") })}>
        <Typography.Title level={1} className="bc-list-title">{t("nav.apps")}</Typography.Title>
        <ul className="bc-apps-list" aria-label={t("apps.builtIn")}>
          {BUILT_IN_APPS.map((app) => <li key={app}>
            <button type="button" className="bc-apps-item" aria-current={selected === app ? "true" : undefined} onClick={() => choose(app)}>
              <span className="bc-apps-icon" aria-hidden="true">{ICONS[app]}</span>
              <span className="bc-apps-name">{t(`apps.app.${app}.name`)}</span>
              {isBlocked(app) && <span className="bc-apps-blocked">{t("apps.blocked")}</span>}
            </button>
          </li>)}
        </ul>
        {upload && <ul className="bc-apps-list" aria-label={t("apps.custom.title")}>
          <li><button type="button" className="bc-apps-item" aria-current={selected === "custom" ? "true" : undefined} onClick={() => choose("custom")}>
            <span className="bc-apps-icon" aria-hidden="true"><AppstoreAddOutlined /></span>
            <span className="bc-apps-name">{t("apps.custom.title")}</span>
          </button></li>
        </ul>}
      </section>
      <section className="bc-content" aria-label={t("shell.content")}>
        <button type="button" className="bc-apps-back" aria-label={t("apps.back")} onClick={() => setOpen(false)}><ArrowLeftOutlined aria-hidden="true" /></button>
        {selected === "custom" ? <MyAppSubmissions /> : <article className="bc-apps-detail">
          <span className="bc-apps-icon bc-apps-icon-large" aria-hidden="true">{ICONS[selected]}</span>
          <Typography.Title level={2}>{t(`apps.app.${selected}.name`)}</Typography.Title>
          <Typography.Paragraph>{t(`apps.app.${selected}.body`)}</Typography.Paragraph>
          <Typography.Paragraph type="secondary">{t(`apps.app.${selected}.where`)}</Typography.Paragraph>
          {isBlocked(selected) && <Typography.Paragraph role="status" type="warning">{t("apps.blockedBody")}</Typography.Paragraph>}
        </article>}
      </section>
    </div>
  );
}
