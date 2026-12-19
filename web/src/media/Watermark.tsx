import { useId } from "react";

/** A meeting's watermarks (T-596): on shared content, on video, and the text drawn (the viewer's own email address). */
export interface CallWatermark { sharedContent: boolean; video: boolean; text: string;
  /** How each looks, from the organiser's meeting policy (T-759): opacity in percent, "Tiled" or "Centered". */
  videoOpacity?: number; videoPattern?: string; sharedContentOpacity?: number; sharedContentPattern?: string }

/** The opacity when the ticket says none (T-596's look). */
export const DEFAULT_WATERMARK_OPACITY = 22;

/**
 * The viewer's own address drawn across a picture (T-596; Microsoft Learn "Require a watermark for sensitive Teams meetings", updated
 * 2026-07-09, read 2026-12-15: the watermark "displays the email address" of each participant): in rows of slanted text, or once across
 * the middle, as faint as the organiser's policy says (T-759). It lies over the picture and lets every click through.
 */
export function Watermark({ text, opacity = DEFAULT_WATERMARK_OPACITY, pattern = "Tiled" }: { text: string; opacity?: number; pattern?: string }) {
  const id = `bc-watermark-${useId().replace(/:/g, "")}`;
  const width = Math.max(160, text.length * 9 + 40);
  const fill = Math.min(1, Math.max(0, opacity / 100));
  const style = { fillOpacity: fill, strokeOpacity: fill / 2 };
  if (pattern === "Centered") {
    return <svg className="bc-call-watermark" aria-hidden="true" data-watermark={text} data-pattern="Centered" viewBox="0 0 400 225"
      preserveAspectRatio="xMidYMid meet">
      <text x="200" y="112" fontSize={Math.min(28, 640 / Math.max(1, text.length))} fontFamily="system-ui, sans-serif" textAnchor="middle"
        dominantBaseline="middle" transform="rotate(-20 200 112)" style={style}>{text}</text>
    </svg>;
  }

  return <svg className="bc-call-watermark" aria-hidden="true" data-watermark={text} data-pattern="Tiled">
    <defs>
      <pattern id={id} width={width} height={90} patternUnits="userSpaceOnUse" patternTransform="rotate(-25)">
        <text x="0" y="50" fontSize="15" fontFamily="system-ui, sans-serif" style={style}>{text}</text>
      </pattern>
    </defs>
    <rect width="100%" height="100%" fill={`url(#${id})`} />
  </svg>;
}
