import { ApiOutlined, BarChartOutlined, GlobalOutlined, SendOutlined } from "@ant-design/icons";
import { Typography } from "antd";
import { useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { useSession } from "../../store/session";
import { BUILT_IN_APPS, type BuiltInApp } from "./appAccess";

const ICONS: Record<BuiltInApp, ReactNode> = {
  incomingWebhook: <ApiOutlined />, outgoingWebhook: <SendOutlined />, website: <GlobalOutlined />, polls: <BarChartOutlined />,
};

/**
 * Apps: the apps BlueChat comes with, what each does and where to find it, and whether the organisation's app permission
 * policy blocks it for this person (T-237, docs/00 D73).
 */
export default function AppsPage() {
  const { t } = useTranslation();
  const blocked = useSession((s) => s.me?.blockedApps ?? []);
  const [selected, setSelected] = useState<BuiltInApp>(BUILT_IN_APPS[0]);
  const isBlocked = (app: BuiltInApp) => blocked.includes(app);
  return (
    <div className="bc-module">
      <section className="bc-list" aria-label={t("shell.list", { app: t("nav.apps") })}>
        <Typography.Title level={1} className="bc-list-title">{t("nav.apps")}</Typography.Title>
        <ul className="bc-apps-list" aria-label={t("apps.builtIn")}>
          {BUILT_IN_APPS.map((app) => <li key={app}>
            <button type="button" className="bc-apps-item" aria-current={selected === app ? "true" : undefined} onClick={() => setSelected(app)}>
              <span className="bc-apps-icon" aria-hidden="true">{ICONS[app]}</span>
              <span className="bc-apps-name">{t(`apps.app.${app}.name`)}</span>
              {isBlocked(app) && <span className="bc-apps-blocked">{t("apps.blocked")}</span>}
            </button>
          </li>)}
        </ul>
      </section>
      <section className="bc-content" aria-label={t("shell.content")}>
        <article className="bc-apps-detail">
          <span className="bc-apps-icon bc-apps-icon-large" aria-hidden="true">{ICONS[selected]}</span>
          <Typography.Title level={2}>{t(`apps.app.${selected}.name`)}</Typography.Title>
          <Typography.Paragraph>{t(`apps.app.${selected}.body`)}</Typography.Paragraph>
          <Typography.Paragraph type="secondary">{t(`apps.app.${selected}.where`)}</Typography.Paragraph>
          {isBlocked(selected) && <Typography.Paragraph role="status" type="warning">{t("apps.blockedBody")}</Typography.Paragraph>}
        </article>
      </section>
    </div>
  );
}
