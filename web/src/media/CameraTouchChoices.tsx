import { useTranslation } from "react-i18next";
import { canTouch, type Touch } from "./cameraTouch";

/** The two touch-ups of my camera (T-989), before joining and in the menu beside Camera; absent where the browser cannot do them. */
export function CameraTouchChoices({ touch, onChange }: { touch: Touch; onChange: (touch: Touch) => void }) {
  const { t } = useTranslation();
  if (!canTouch()) return null;
  return <>
    <label className="bc-prejoin-check" title={t("call.brightenHint")}><input type="checkbox" checked={touch.brighten}
      onChange={(event) => onChange({ ...touch, brighten: event.target.checked })} />{t("call.brighten")}</label>
    <label className="bc-prejoin-check" title={t("call.softenHint")}><input type="checkbox" checked={touch.soften}
      onChange={(event) => onChange({ ...touch, soften: event.target.checked })} />{t("call.soften")}</label>
  </>;
}
