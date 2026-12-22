import { useSession } from "../../store/session";
import { EmptyModule } from "../../layout/EmptyModule";
import { AuditAdmin } from "./AuditAdmin";
import { BarriersDlpAdmin } from "./BarriersDlpAdmin";
import { CallQualityAdmin } from "./CallQualityAdmin";
import { ComplianceAdmin } from "./ComplianceAdmin";
import { EDiscoveryAdmin } from "./EDiscoveryAdmin";
import { MessageReportsAdmin } from "./MessageReportsAdmin";
import { SecurityDetectionsAdmin } from "./SecurityDetectionsAdmin";
import { CustomRolesAdmin } from "./CustomRolesAdmin";
import { TeamsAdmin } from "./TeamsAdmin";
import { TemplatesAdmin } from "./TemplatesAdmin";
import { TeamUsageAdmin } from "./TeamUsageAdmin";
import { UsageAdmin } from "./UsageAdmin";
import { PoliciesAdmin } from "./PoliciesAdmin";
import { AppsAdmin } from "./AppsAdmin";
import { BotsAdmin } from "./BotsAdmin";
import { BrandedReactionsAdmin } from "./BrandedReactionsAdmin";
import { HolidaysAdmin } from "./HolidaysAdmin";
import { MeetingThemesAdmin } from "./MeetingThemesAdmin";
import { MeetingLabelsAdmin } from "./MeetingLabelsAdmin";
import { MeetingTemplatesAdmin } from "./MeetingTemplatesAdmin";
import { RoomsAdmin } from "./RoomsAdmin";
import "./AdminPage.css";

/** Admin (spec §10.2): what the signed-in person's permissions allow; the rest arrives in its phase (spec §14). */
/** A stable empty list for the selector below (a new [] each time re-renders without end once the session is gone). */
const NO_PERMISSIONS: string[] = [];

export default function AdminPage() {
  const permissions = useSession((s) => s.me?.permissions ?? NO_PERMISSIONS);
  const policies = permissions.includes("chat.admin.policies.view");
  const audit = permissions.includes("chat.admin.audit.view");
  const reports = permissions.includes("chat.admin.reports.view");
  const teams = permissions.includes("chat.admin.teams.view");
  const compliance = permissions.includes("chat.admin.compliance.view");
  const ediscovery = permissions.includes("chat.admin.ediscovery.run");
  const templates = permissions.includes("chat.admin.teams.templates.edit");
  const roles = permissions.includes("chat.admin.roles.view");
  if (!policies && !audit && !reports && !teams && !compliance && !ediscovery && !templates && !roles) return <EmptyModule module="admin" />;
  return <div className="bc-admin">
    {teams && <TeamsAdmin canEdit={permissions.includes("chat.admin.teams.edit")} />}
    {templates && <TemplatesAdmin />}
    {policies && <PoliciesAdmin canEdit={permissions.includes("chat.admin.policies.edit")} />}
    {policies && <AppsAdmin canEdit={permissions.includes("chat.admin.policies.edit")} />}
    {policies && <BotsAdmin canEdit={permissions.includes("chat.admin.policies.edit")} />}
    {policies && <BrandedReactionsAdmin canEdit={permissions.includes("chat.admin.policies.edit")} />}
    {policies && <HolidaysAdmin canEdit={permissions.includes("chat.admin.policies.edit")} />}
    {policies && <MeetingThemesAdmin canEdit={permissions.includes("chat.admin.policies.edit")} />}
    {policies && <MeetingLabelsAdmin canEdit={permissions.includes("chat.admin.policies.edit")} />}
    {policies && <MeetingTemplatesAdmin canEdit={permissions.includes("chat.admin.policies.edit")} />}
    {policies && <RoomsAdmin canEdit={permissions.includes("chat.admin.policies.edit")} />}
    {reports && <UsageAdmin />}
    {reports && <TeamUsageAdmin />}
    {reports && <CallQualityAdmin />}
    {compliance && <ComplianceAdmin canEdit={permissions.includes("chat.admin.compliance.edit")} />}
    {compliance && <BarriersDlpAdmin canEdit={permissions.includes("chat.admin.compliance.edit")} canSeeMatches={audit} />}
    {compliance && <MessageReportsAdmin canEdit={permissions.includes("chat.admin.compliance.edit")} />}
    {compliance && <SecurityDetectionsAdmin />}
    {roles && <CustomRolesAdmin canEdit={permissions.includes("chat.admin.roles.edit")} />}
    {ediscovery && <EDiscoveryAdmin />}
    {audit && <AuditAdmin />}
  </div>;
}
