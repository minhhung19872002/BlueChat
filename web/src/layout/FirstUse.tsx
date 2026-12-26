import type { ReactNode } from "react";
import { useTranslation } from "react-i18next";

/** A screen with nothing in it yet (T-995): what will be here, and the next step this person may take. */
export function FirstUse({ screen, icon, note, children }: { screen: "activity" | "chat" | "teams"; icon: ReactNode; /** In place of the usual explanation. */ note?: string; children?: ReactNode }) {
  const { t } = useTranslation();
  return (
    <div className="bc-first-use">
      <span className="bc-first-use-icon" aria-hidden="true">{icon}</span>
      <h2>{t(`empty.${screen}.title`)}</h2>
      <p>{note ?? t(`firstUse.${screen}`)}</p>
      {children && <div className="bc-first-use-steps">{children}</div>}
    </div>
  );
}
