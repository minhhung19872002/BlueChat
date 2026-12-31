import { Fragment, type ReactElement } from "react";
import { useTranslation } from "react-i18next";
import { Link, useSearchParams } from "react-router-dom";
import { useSession } from "../../store/session";
import { EmptyModule } from "../../layout/EmptyModule";
import { AuditAdmin } from "./AuditAdmin";
import { BarriersDlpAdmin } from "./BarriersDlpAdmin";
import { CallMonitorAdmin } from "./CallMonitorAdmin";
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
import { TeamLabelsAdmin } from "./TeamLabelsAdmin";
import { MeetingTemplatesAdmin } from "./MeetingTemplatesAdmin";
import { RoomsAdmin } from "./RoomsAdmin";
import { DesksAdmin } from "./DesksAdmin";
import "./AdminPage.css";

/** Admin (spec §10.2): what the signed-in person's permissions allow; the rest arrives in its phase (spec §14). */
/** A stable empty list for the selector below (a new [] each time re-renders without end once the session is gone). */
const NO_PERMISSIONS: string[] = [];

/** The sections' groups, in the order the list shows them (T-908). */
const GROUPS = ["teams", "org", "meetings", "reportsGroup", "safety"] as const;
type Group = (typeof GROUPS)[number];

export default function AdminPage() {
  const { t } = useTranslation();
  const [params, setParams] = useSearchParams();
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
  const sections: { group: Group; key: string; show: boolean; view: ReactElement }[] = [
    { group: "teams", key: "teams", show: teams, view: <TeamsAdmin canEdit={permissions.includes("chat.admin.teams.edit")} /> },
    { group: "teams", key: "templates", show: templates, view: <TemplatesAdmin /> },
    { group: "teams", key: "teamLabels", show: policies, view: <TeamLabelsAdmin canEdit={permissions.includes("chat.admin.policies.edit")} /> },
    { group: "org", key: "policies", show: policies, view: <PoliciesAdmin canEdit={permissions.includes("chat.admin.policies.edit")} /> },
    { group: "org", key: "apps", show: policies, view: <AppsAdmin canEdit={permissions.includes("chat.admin.policies.edit")} /> },
    { group: "org", key: "bots", show: policies, view: <BotsAdmin canEdit={permissions.includes("chat.admin.policies.edit")} /> },
    { group: "org", key: "brandedReactions", show: policies, view: <BrandedReactionsAdmin canEdit={permissions.includes("chat.admin.policies.edit")} /> },
    { group: "org", key: "roles", show: roles, view: <CustomRolesAdmin canEdit={permissions.includes("chat.admin.roles.edit")} /> },
    { group: "meetings", key: "holidays", show: policies, view: <HolidaysAdmin canEdit={permissions.includes("chat.admin.policies.edit")} /> },
    { group: "meetings", key: "meetingThemes", show: policies, view: <MeetingThemesAdmin canEdit={permissions.includes("chat.admin.policies.edit")} /> },
    { group: "meetings", key: "meetingLabels", show: policies, view: <MeetingLabelsAdmin canEdit={permissions.includes("chat.admin.policies.edit")} /> },
    { group: "meetings", key: "meetingTemplates", show: policies, view: <MeetingTemplatesAdmin canEdit={permissions.includes("chat.admin.policies.edit")} /> },
    { group: "meetings", key: "rooms", show: policies, view: <RoomsAdmin canEdit={permissions.includes("chat.admin.policies.edit")} /> },
    { group: "meetings", key: "desks", show: policies, view: <DesksAdmin canEdit={permissions.includes("chat.admin.policies.edit")} /> },
    { group: "reportsGroup", key: "usage", show: reports, view: <UsageAdmin /> },
    { group: "reportsGroup", key: "teamUsage", show: reports, view: <TeamUsageAdmin /> },
    { group: "reportsGroup", key: "monitor", show: reports, view: <CallMonitorAdmin /> },
    { group: "reportsGroup", key: "quality", show: reports, view: <CallQualityAdmin /> },
    { group: "safety", key: "compliance", show: compliance, view: <ComplianceAdmin canEdit={permissions.includes("chat.admin.compliance.edit")} /> },
    { group: "safety", key: "barriers", show: compliance, view: <BarriersDlpAdmin canEdit={permissions.includes("chat.admin.compliance.edit")} canSeeMatches={audit} /> },
    { group: "safety", key: "reports", show: compliance, view: <MessageReportsAdmin canEdit={permissions.includes("chat.admin.compliance.edit")} /> },
    { group: "safety", key: "detections", show: compliance, view: <SecurityDetectionsAdmin /> },
    { group: "safety", key: "ediscovery", show: ediscovery, view: <EDiscoveryAdmin /> },
    { group: "safety", key: "audit", show: audit, view: <AuditAdmin /> },
  ];
  const shown = sections.filter((section) => section.show);
  // One section at a time, named in the address; "all" is the whole page at once, for searching it (and for the acceptance scripts).
  const all = params.get("s") === "all";
  const current = shown.find((section) => section.key === params.get("s")) ?? shown[0]!;
  const title = (key: string) => t(`admin.${key}.title`);
  const open = (key: string) => setParams({ s: key });
  const groups = GROUPS.map((group) => ({ group, items: shown.filter((section) => section.group === group) })).filter((group) => group.items.length > 0);
  return <div className="bc-admin-layout">
    <nav className="bc-admin-nav" aria-label={t("nav.admin")}>
      {groups.map(({ group, items }) => <div key={group} role="group" aria-label={t(`admin.groups.${group}`)}>
        <h3>{t(`admin.groups.${group}`)}</h3>
        {items.map(({ key }) => <Link key={key} to={{ search: `?s=${key}` }} aria-current={!all && key === current.key ? "page" : undefined}>{title(key)}</Link>)}
      </div>)}
    </nav>
    <div className="bc-admin">
      <label className="bc-admin-pick">{t("admin.section")}
        <select value={all ? "" : current.key} onChange={(event) => open(event.target.value)}>
          {all && <option value="" disabled />}
          {groups.map(({ group, items }) => <optgroup key={group} label={t(`admin.groups.${group}`)}>{items.map(({ key }) => <option key={key} value={key}>{title(key)}</option>)}</optgroup>)}
        </select></label>
      {(all ? shown : [current]).map((section) => <Fragment key={section.key}>{section.view}</Fragment>)}
    </div>
  </div>;
}
