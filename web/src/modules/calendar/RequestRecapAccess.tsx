import { useState } from "react";
import { useTranslation } from "react-i18next";
import { meetingsApi } from "../../api/meetings";

/**
 * "Anyone who doesn't already have access to the recap can request access." (T-882; Microsoft Support "Recap in Microsoft Teams",
 * read 2026-12-21): shown where a recap's link did not open; the organisers are told and answer from the recap.
 */
export function RequestRecapAccess({ meetingId }: { meetingId: string }) {
  const { t } = useTranslation();
  const [state, setState] = useState<"idle" | "sending" | "sent" | "failed">("idle");
  if (state === "sent") return <span role="status">{t("recap.requestSent")}</span>;
  return <>
    <button type="button" disabled={state === "sending"} onClick={() => {
      setState("sending");
      meetingsApi.requestRecapAccess(meetingId).then(() => setState("sent"), () => setState("failed"));
    }}>{t("recap.requestAccess")}</button>
    {state === "failed" && <span role="alert">{t("recap.requestFailed")}</span>}
  </>;
}
