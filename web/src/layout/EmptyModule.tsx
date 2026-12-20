import { AppstoreOutlined, SafetyOutlined } from "@ant-design/icons";
import { Typography } from "antd";
import { useTranslation } from "react-i18next";
import { railApps } from "./apps";

/**
 * A module with nothing to show yet: its list pane says so, the content pane says nothing is selected.
 * This is the real empty state of the module, not a placeholder of features (spec §16: no stubs).
 */
export function EmptyModule({ module }: { module: "activity" | "chat" | "teams" | "calendar" | "calls" | "files" | "apps" | "events" | "admin" }) {
  const { t } = useTranslation();
  const icon = railApps.find((app) => app.key === module)?.icon ?? (module === "admin" ? <SafetyOutlined /> : <AppstoreOutlined />);
  return (
    <div className="bc-module">
      <section className="bc-list" aria-label={t("shell.list", { app: t(`nav.${module}`) })}>
        <Typography.Title level={1} className="bc-list-title">
          {t(`nav.${module}`)}
        </Typography.Title>
        <div className="bc-list-empty">
          <span className="bc-list-empty-icon" aria-hidden="true">{icon}</span>
          <Typography.Text strong>{t(`empty.${module}.title`)}</Typography.Text>
          <Typography.Text type="secondary">{t(`empty.${module}.body`)}</Typography.Text>
        </div>
      </section>
      <section className="bc-content" aria-label={t("shell.content")}>
        <div className="bc-content-empty">
          <span className="bc-content-empty-icon" aria-hidden="true">{icon}</span>
          <Typography.Title level={2}>{t(`empty.${module}.title`)}</Typography.Title>
          <Typography.Paragraph type="secondary">{t(`empty.${module}.body`)}</Typography.Paragraph>
        </div>
      </section>
    </div>
  );
}
