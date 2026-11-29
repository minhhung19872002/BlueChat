import { FilesWorkspace } from "./FilesWorkspace";

/** Files: Phase 1 shows the module's empty state; its features arrive in their phases (spec §14). */
export default function FilesPage() {
  return <FilesWorkspace files={[]} selectedId={null} unavailable />;
}
