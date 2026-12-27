import { createContext, useContext, useEffect, useRef, useState, type ReactNode } from "react";

/** The card of the channel shown (T-739), for the places in it where the channel is mentioned; null where the page has no card. */
export const ChannelCardContext = createContext<ReactNode>(null);

const MENTION = "span[data-type='mention'][data-id='channel']";
/** Time to move the pointer from the mention to the card. */
const LINGER_MS = 250;
const [CARD_WIDTH, CARD_HEIGHT] = [360, 280];

/**
 * What was written in a channel, with the channel card on each mention of the channel (Microsoft Support "View channel cards in Microsoft
 * Teams", read 2026-12-20: "hover over the channel name or avatar while viewing the channel, or whenever the channel is mentioned"). The
 * keyboard reaches the mention and, after it, the card; Escape closes it.
 */
export function ChannelMention({ children }: { children: ReactNode }) {
  const card = useContext(ChannelCardContext);
  const box = useRef<HTMLDivElement>(null);
  const [at, setAt] = useState<{ left: number; top?: number; bottom?: number } | null>(null);
  const closing = useRef<number | undefined>(undefined);
  const stay = () => window.clearTimeout(closing.current);
  const leave = () => { stay(); closing.current = window.setTimeout(() => setAt(null), LINGER_MS); };
  useEffect(() => () => window.clearTimeout(closing.current), []);
  useEffect(() => {
    if (!card) return;
    for (const span of box.current?.querySelectorAll<HTMLElement>(MENTION) ?? []) {
      span.tabIndex = 0;
      span.setAttribute("role", "button");
      span.setAttribute("aria-haspopup", "dialog");
    }
  });
  // The card stands where the mention was: once something scrolls, that is no longer so.
  useEffect(() => {
    if (!at) return;
    const close = () => setAt(null);
    window.addEventListener("scroll", close, true);
    return () => window.removeEventListener("scroll", close, true);
  }, [at]);
  if (!card) return <>{children}</>;
  const mention = (target: EventTarget) => target instanceof Element ? target.closest<HTMLElement>(MENTION) : null;
  const open = (target: EventTarget) => {
    const span = mention(target);
    if (!span) return;
    stay();
    const place = span.getBoundingClientRect();
    const left = Math.max(8, Math.min(place.left, window.innerWidth - CARD_WIDTH - 8));
    setAt(place.bottom + CARD_HEIGHT > window.innerHeight && place.top > CARD_HEIGHT ? { left, bottom: window.innerHeight - place.top } : { left, top: place.bottom });
  };
  return <div ref={box} onMouseOver={(event) => open(event.target)} onMouseOut={(event) => { if (mention(event.target)) leave(); }} onFocus={(event) => open(event.target)}
    onBlur={(event) => { if (!(event.relatedTarget instanceof Element && event.relatedTarget.closest(".bc-channel-mention-card"))) setAt(null); }}
    onKeyDown={(event) => { if (event.key === "Escape" && at) { event.stopPropagation(); setAt(null); } }}>
    {children}
    {at && <div className="bc-channel-mention-card" style={at} onMouseEnter={stay} onMouseLeave={leave} onClick={(event) => event.stopPropagation()}>{card}</div>}
  </div>;
}
