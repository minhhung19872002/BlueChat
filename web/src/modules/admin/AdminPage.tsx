import { EmptyModule } from "../../layout/EmptyModule";

/** Admin: Phase 1 shows the module's empty state; its features arrive in their phases (spec §14). */
export default function AdminPage() {
  return <EmptyModule module="admin" />;
}
