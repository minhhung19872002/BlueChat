import { useId } from "react";

/** A meeting's watermarks (T-596): on shared content, on video, and the text drawn (the viewer's own email address). */
export interface CallWatermark { sharedContent: boolean; video: boolean; text: string }

/**
 * The viewer's own address drawn across a picture in rows of slanted, faint text (T-596; Microsoft Learn "Require a watermark for
 * sensitive Teams meetings", updated 2026-07-09, read 2026-12-15: the watermark "displays the email address" of each participant).
 * It lies over the picture and lets every click through.
 */
export function Watermark({ text }: { text: string }) {
  const pattern = `bc-watermark-${useId().replace(/:/g, "")}`;
  const width = Math.max(160, text.length * 9 + 40);
  return <svg className="bc-call-watermark" aria-hidden="true" data-watermark={text}>
    <defs>
      <pattern id={pattern} width={width} height={90} patternUnits="userSpaceOnUse" patternTransform="rotate(-25)">
        <text x="0" y="50" fontSize="15" fontFamily="system-ui, sans-serif">{text}</text>
      </pattern>
    </defs>
    <rect width="100%" height="100%" fill={`url(#${pattern})`} />
  </svg>;
}
