import { DownloadOutlined } from "@ant-design/icons";
import { Button, Card } from "antd";
import { useTranslation } from "react-i18next";
import { useDesktopRelease } from "../../api/desktopRelease";

/** The Windows app, offered to people who use BlueChat in a browser (T-901); nothing while the server has no release. */
export function GetDesktopAppCard() {
  const { t } = useTranslation();
  const release = useDesktopRelease();
  if (!release) return null;
  return <Card title={<h2 className="bc-card-title">{t("settings.desktopApp")}</h2>}>
    <p>{t("settings.getDesktopHelp")}</p>
    <Button type="primary" icon={<DownloadOutlined />} href={release.url} download>{t("settings.getDesktop")}</Button>
    <p>{t("settings.getDesktopVersion", { version: release.version, size: Math.ceil(release.size / 1_048_576) })}</p>
  </Card>;
}
