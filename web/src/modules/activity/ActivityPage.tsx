import { ActivityWorkspace } from "./ActivityWorkspace";

/** Activity: Phase 1 shows the module's empty state; its features arrive in their phases (spec §14). */
export default function ActivityPage() {
  return <ActivityWorkspace items={[]} selectedId={null} unavailable />;
}
