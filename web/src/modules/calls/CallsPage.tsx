import { EmptyModule } from "../../layout/EmptyModule";

/** Calls: Phase 1 shows the module's empty state; its features arrive in their phases (spec §14). */
export default function CallsPage() {
  return <EmptyModule module="calls" />;
}
