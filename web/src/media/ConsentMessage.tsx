import { Fragment } from "react";

const LINK = /\[([^\]\n]+)\]\((https:\/\/[^\s()]+)\)/g;

/**
 * The organisation's message to agree to before joining (T-494). Its administrator writes links as in Teams, `[privacy statement](https://…)`
 * (T-1045; learn.microsoft.com/microsoftteams/pre-meeting-consent, updated 2026-10-02): https only, opened beside the page; the rest is plain text.
 */
export function ConsentMessage({ text }: { text: string }) {
  const parts: (string | { label: string; href: string })[] = [];
  let from = 0;
  for (const match of text.matchAll(LINK)) {
    parts.push(text.slice(from, match.index), { label: match[1]!, href: match[2]! });
    from = match.index + match[0].length;
  }
  parts.push(text.slice(from));
  return <p className="bc-call-consent-text">{parts.map((part, i) => <Fragment key={i}>
    {typeof part === "string" ? part : <a href={part.href} target="_blank" rel="noopener noreferrer">{part.label}</a>}</Fragment>)}</p>;
}
