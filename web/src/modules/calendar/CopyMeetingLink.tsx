import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";

/** The address people open to join a meeting (T-348). */
export const meetingLink = (joinCode: string) => `${window.location.origin}/meet/${joinCode}`;

/** "Copy link" for a meeting (T-348): its join address goes to the clipboard, to paste in an email or another chat. */
export function CopyMeetingLink({ joinCode }: { joinCode: string }) {
  const { t } = useTranslation();
  const [state, setState] = useState<"idle" | "copied" | "failed">("idle");
  useEffect(() => {
    if (state === "idle") return;
    const timer = window.setTimeout(() => setState("idle"), 3000);
    return () => window.clearTimeout(timer);
  }, [state]);
  const copy = () => {
    const write = navigator.clipboard?.writeText(meetingLink(joinCode));
    if (!write) { setState("failed"); return; }
    void write.then(() => setState("copied"), () => setState("failed"));
  };
  return <>
    <button type="button" onClick={copy}>{t("meeting.copyLink")}</button>
    {state !== "idle" && <span role="status" className="bc-meeting-hint">{t(state === "copied" ? "meeting.linkCopied" : "meeting.linkCopyFailed")}</span>}
  </>;
}
