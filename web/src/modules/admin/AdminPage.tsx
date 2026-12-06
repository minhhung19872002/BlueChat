import { useSession } from "../../store/session";
import { EmptyModule } from "../../layout/EmptyModule";
import { PoliciesAdmin } from "./PoliciesAdmin";
import "./AdminPage.css";

/** Admin (spec §10.2): what the signed-in person's permissions allow; the rest arrives in its phase (spec §14). */
export default function AdminPage() {
  const permissions = useSession((s) => s.me?.permissions ?? []);
  const policies = permissions.includes("chat.admin.policies.view");
  if (!policies) return <EmptyModule module="admin" />;
  return <div className="bc-admin">
    <PoliciesAdmin canEdit={permissions.includes("chat.admin.policies.edit")} />
  </div>;
}
