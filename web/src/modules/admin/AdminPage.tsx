import { useSession } from "../../store/session";
import { EmptyModule } from "../../layout/EmptyModule";
import { AuditAdmin } from "./AuditAdmin";
import { CallQualityAdmin } from "./CallQualityAdmin";
import { ComplianceAdmin } from "./ComplianceAdmin";
import { TeamsAdmin } from "./TeamsAdmin";
import { UsageAdmin } from "./UsageAdmin";
import { PoliciesAdmin } from "./PoliciesAdmin";
import "./AdminPage.css";

/** Admin (spec §10.2): what the signed-in person's permissions allow; the rest arrives in its phase (spec §14). */
export default function AdminPage() {
  const permissions = useSession((s) => s.me?.permissions ?? []);
  const policies = permissions.includes("chat.admin.policies.view");
  const audit = permissions.includes("chat.admin.audit.view");
  const reports = permissions.includes("chat.admin.reports.view");
  const teams = permissions.includes("chat.admin.teams.view");
  const compliance = permissions.includes("chat.admin.compliance.view");
  if (!policies && !audit && !reports && !teams && !compliance) return <EmptyModule module="admin" />;
  return <div className="bc-admin">
    {teams && <TeamsAdmin canEdit={permissions.includes("chat.admin.teams.edit")} />}
    {policies && <PoliciesAdmin canEdit={permissions.includes("chat.admin.policies.edit")} />}
    {reports && <UsageAdmin />}
    {reports && <CallQualityAdmin />}
    {compliance && <ComplianceAdmin canEdit={permissions.includes("chat.admin.compliance.edit")} />}
    {audit && <AuditAdmin />}
  </div>;
}
