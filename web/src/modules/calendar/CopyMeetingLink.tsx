import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { meetingsApi } from "../../api/meetings";

/** Text that may still be on its way: Safari lets a page write to the clipboard only within the click, so it is given the promise. */
async function writeLater(text: Promise<string>): Promise<void> {
  if (typeof ClipboardItem !== "undefined" && navigator.clipboard?.write) {
    try {
      await navigator.clipboard.write([new ClipboardItem({ "text/plain": text.then((value) => new Blob([value], { type: "text/plain" })) })]);
      return;
    } catch { /* an older browser takes no promise here: below */ }
  }
  await navigator.clipboard.writeText(await text);
}

/**
 * "Copy link" for a meeting (T-348): the address people open to join goes to the clipboard, to paste in an email or another chat. With only the
 * meeting, the link is asked for on the click: it carries the meeting's secret for those who may share it (T-1000), so whoever gets it types nothing.
 */
export function CopyMeetingLink({ meetingId, link }: { meetingId: string; link?: string }) {
  const { t } = useTranslation();
  const [state, setState] = useState<"idle" | "copied" | "failed">("idle");
  useEffect(() => {
    if (state === "idle") return;
    const timer = window.setTimeout(() => setState("idle"), 3000);
    return () => window.clearTimeout(timer);
  }, [state]);
  const copy = () => void writeLater(link ? Promise.resolve(link) : meetingsApi.joinInfo(meetingId).then((info) => info.link))
    .then(() => setState("copied"), () => setState("failed"));
  return <>
    <button type="button" onClick={copy}>{t("meeting.copyLink")}</button>
    {state !== "idle" && <span role="status" className="bc-meeting-hint">{t(state === "copied" ? "meeting.linkCopied" : "meeting.linkCopyFailed")}</span>}
  </>;
}
