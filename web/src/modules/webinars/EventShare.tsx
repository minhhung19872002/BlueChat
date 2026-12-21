import { useState } from "react";
import { useTranslation } from "react-i18next";

/**
 * Sharing a public event from its site once registered (T-867): plain share links of the networks and a mail, no scripts of theirs on
 * the page, plus copying the link; the organiser may turn it off ("Allow sharing to social media from event site").
 */
export function EventShare({ title, link }: { title: string; link: string }) {
  const { t } = useTranslation();
  const [copied, setCopied] = useState(false);
  const url = encodeURIComponent(link);
  const text = encodeURIComponent(title);
  const targets: [string, string][] = [
    ["LinkedIn", `https://www.linkedin.com/sharing/share-offsite/?url=${url}`],
    ["X", `https://twitter.com/intent/tweet?url=${url}&text=${text}`],
    ["Facebook", `https://www.facebook.com/sharer/sharer.php?u=${url}`],
  ];
  return <div className="bc-event-share" role="group" aria-label={t("webinar.shareEvent")}>
    <span>{t("webinar.shareEvent")}</span>
    {targets.map(([name, href]) => <a key={name} href={href} target="_blank" rel="noopener noreferrer">{name}</a>)}
    <a href={`mailto:?subject=${text}&body=${url}`}>{t("webinar.shareByMail")}</a>
    <button type="button" onClick={() => void navigator.clipboard.writeText(link).then(() => setCopied(true)).catch(() => undefined)}>
      {copied ? t("webinar.linkCopied") : t("webinar.copyLink")}</button>
  </div>;
}
