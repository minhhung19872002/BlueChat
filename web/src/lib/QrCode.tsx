import { useMemo } from "react";
import { encodeQr } from "./qrEncode";
import "./QrCode.css";

/** A QR code (T-644) as an SVG: dark modules on white with the four-module quiet zone, whatever the theme, so cameras read it. */
export function QrCode({ text, label, size = 192 }: { text: string; label: string; size?: number }) {
  const matrix = useMemo(() => encodeQr(text), [text]);
  const extent = matrix.length + 8;
  const path = matrix.flatMap((row, y) => row.flatMap((dark, x) => (dark ? [`M${x + 4} ${y + 4}h1v1h-1z`] : []))).join("");
  return (
    <svg className="bc-qr" role="img" aria-label={label} width={size} height={size} viewBox={`0 0 ${extent} ${extent}`} shapeRendering="crispEdges">
      <rect className="bc-qr-light" width={extent} height={extent} />
      <path className="bc-qr-dark" d={path} />
    </svg>
  );
}
