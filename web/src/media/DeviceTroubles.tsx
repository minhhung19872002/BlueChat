import { useTranslation } from "react-i18next";
import type { DeviceTrouble } from "./openDevices";

/** Why my microphone or camera did not open, and what to do about it (BUG-335); nothing when nothing is wrong. */
export function DeviceTroubles({ mic, camera, onRetry, onClose }: { mic?: DeviceTrouble | null; camera?: DeviceTrouble | null; onRetry?: () => void; onClose?: () => void }) {
  const { t } = useTranslation();
  if (!mic && !camera) return null;
  return <div className="bc-call-trouble" role="alert">
    {mic && <p>{t(`call.trouble.mic_${mic}`)}</p>}
    {camera && <p>{t(`call.trouble.camera_${camera}`)}</p>}
    {(mic === "refused" || camera === "refused") && <p>{t("call.trouble.allow")}</p>}
    {onRetry && <button type="button" onClick={onRetry}>{t("call.trouble.retry")}</button>}
    {onClose && <button type="button" onClick={onClose}>{t("call.dismiss")}</button>}
  </div>;
}
