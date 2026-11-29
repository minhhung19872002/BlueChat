import { TeamsWorkspace } from "./TeamsWorkspace";

/** Teams: Phase 1 shows the module's empty state; its features arrive in their phases (spec §14). */
export default function TeamsPage() {
  return <TeamsWorkspace teams={[]} selected={null} unavailable />;
}
