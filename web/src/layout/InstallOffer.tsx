import { CloseOutlined, MobileOutlined } from "@ant-design/icons";
import { useTranslation } from "react-i18next";
import { dismissInstallOffer, install, useInstallOffer } from "./appIcon";
import { named } from "./iconTips";
import { useNarrow } from "./useNarrow";

/** One line on a phone, above Activity, while the browser can install BlueChat (T-996). Closed once, it does not come back. */
export function InstallOffer() {
  const { t } = useTranslation();
  const offer = useInstallOffer();
  const narrow = useNarrow();
  if (!offer || !narrow) return null;
  return <section className="bc-install-offer" aria-label={t("install.title")}>
    <MobileOutlined aria-hidden="true" /><p>{t("install.offer")}</p>
    <button type="button" onClick={() => void install().catch(() => undefined)}>{t("install.install")}</button>
    <button type="button" className="bc-install-close" {...named(t("install.dismiss"))} onClick={dismissInstallOffer}><CloseOutlined aria-hidden="true" /></button>
  </section>;
}
