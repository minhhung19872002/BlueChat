import { useState } from "react";
import { FilesWorkspace, type FileSummary } from "../src/modules/files/FilesWorkspace";

const files: FileSummary[] = [
  { id: "notes", name: "Ghi chú dự án mẫu.pdf", sizeBytes: 2_500_000, updatedAt: "2026-11-26T08:00:00Z", location: "Dự án mẫu / Chung" },
  { id: "plan", name: "Kế hoạch mẫu.xlsx", sizeBytes: 54_000, updatedAt: "2026-11-25T08:00:00Z", location: "Ghi chú cá nhân" },
];

export function FilesPreview() {
  const [selected, setSelected] = useState<string | null>(null);
  return <FilesWorkspace files={files} selectedId={selected} onSelect={setSelected} />;
}
