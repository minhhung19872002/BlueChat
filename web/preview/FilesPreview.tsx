import { useState } from "react";
import { FilesWorkspace, type FileSummary } from "../src/modules/files/FilesWorkspace";

const files: FileSummary[] = [
  { id: "notes", name: "Ghi chú dự án mẫu.pdf", sizeBytes: 2_500_000, updatedAt: "2026-11-26T08:00:00Z", location: "Dự án mẫu / Chung" },
  { id: "plan", name: "Kế hoạch mẫu.xlsx", sizeBytes: 54_000, updatedAt: "2026-11-25T08:00:00Z", location: "Ghi chú cá nhân" },
  { id: "photo", name: "Ảnh mẫu.png", sizeBytes: 320_000, updatedAt: "2026-11-24T08:00:00Z", location: "Dự án mẫu / Ý tưởng", thumbnail: samplePicture },
];

/** A picture drawn in the theme's colours, standing in for an uploaded image (T-320). */
function samplePicture(): Promise<string> {
  const canvas = document.createElement("canvas");
  canvas.width = 320;
  canvas.height = 200;
  const context = canvas.getContext("2d")!;
  const style = getComputedStyle(document.documentElement);
  const gradient = context.createLinearGradient(0, 0, 320, 200);
  gradient.addColorStop(0, style.getPropertyValue("--bc-primary").trim());
  gradient.addColorStop(1, style.getPropertyValue("--bc-selected").trim());
  context.fillStyle = gradient;
  context.fillRect(0, 0, 320, 200);
  return new Promise((resolve, reject) => canvas.toBlob((blob) => (blob ? resolve(URL.createObjectURL(blob)) : reject(new Error("no picture")))));
}

export function FilesPreview() {
  const [selected, setSelected] = useState<string | null>(null);
  return <FilesWorkspace files={files} selectedId={selected} onSelect={setSelected} />;
}
