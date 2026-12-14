namespace BlueChat.Domain;

/// <summary>
/// Administrative permissions <c>chat.admin.&lt;group&gt;.&lt;action&gt;</c> (spec §7.2). Every admin endpoint declares one
/// with [RequirePermission]. New permissions are added here and to a role in <see cref="RolePermissions"/>.
/// </summary>
public static class Permissions
{
    public const string AuditView = "chat.admin.audit.view";
    public const string TenantView = "chat.admin.tenant.view";
    public const string TenantEdit = "chat.admin.tenant.edit";
    public const string RolesView = "chat.admin.roles.view";
    public const string RolesEdit = "chat.admin.roles.edit";

    /// <summary>Team templates of the tenant (T-051).</summary>
    public const string TeamTemplatesEdit = "chat.admin.teams.templates.edit";

    /// <summary>Deleting the organisation's custom emojis (T-062): "enabled for Admins by default".</summary>
    public const string CustomEmojisDelete = "chat.admin.emojis.delete";

    /// <summary>Policies of the organisation and who has which (spec §10.2, T-231–T-238).</summary>
    public const string PoliciesView = "chat.admin.policies.view";
    public const string PoliciesEdit = "chat.admin.policies.edit";

    /// <summary>Every team of the organisation: list, members and owners, archive, delete and restore (T-230).</summary>
    public const string TeamsView = "chat.admin.teams.view";
    public const string TeamsEdit = "chat.admin.teams.edit";

    /// <summary>Reports: usage, call quality (spec §10.2, T-241, T-242).</summary>
    public const string ReportsView = "chat.admin.reports.view";

    /// <summary>Retention policies and legal holds (spec §10.3, T-250, T-251).</summary>
    public const string ComplianceView = "chat.admin.compliance.view";
    public const string ComplianceEdit = "chat.admin.compliance.edit";

    /// <summary>Searching and exporting anyone's messages (spec §10.3, T-252): its own permission, every use audited.</summary>
    public const string EDiscovery = "chat.admin.ediscovery.run";

    /// <summary>Platform operator (all tenants).</summary>
    public const string PlatformTenants = "chat.platform.tenants.edit";

    /// <summary>What a custom admin role (T-527) may carry: everything but managing roles and running the platform, so a custom
    /// role never hands out more roles.</summary>
    public static readonly IReadOnlyList<string> Grantable =
    [
        AuditView, TenantView, TenantEdit, RolesView, TeamTemplatesEdit, CustomEmojisDelete, PoliciesView, PoliciesEdit, ReportsView, TeamsView, TeamsEdit,
        ComplianceView, ComplianceEdit, EDiscovery,
    ];

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        AuditView, TenantView, TenantEdit, RolesView, RolesEdit, TeamTemplatesEdit, CustomEmojisDelete, PoliciesView, PoliciesEdit, ReportsView, TeamsView, TeamsEdit, ComplianceView, ComplianceEdit, EDiscovery, PlatformTenants,
    };
}

public static class RolePermissions
{
    public static IReadOnlySet<string> Of(AdminRole role) => role switch
    {
        AdminRole.TenantAdmin => new HashSet<string>(StringComparer.Ordinal)
        {
            Permissions.AuditView, Permissions.TenantView, Permissions.TenantEdit, Permissions.RolesView, Permissions.RolesEdit,
            Permissions.TeamTemplatesEdit, Permissions.CustomEmojisDelete, Permissions.PoliciesView, Permissions.PoliciesEdit, Permissions.ReportsView,
            // Retention, legal holds, barriers and DLP are changed by compliance officers only, so an administrator cannot release
            // a hold and purge what it kept (separation of duties, as Purview roles; BUG-079). Administrators still see them.
            Permissions.TeamsView, Permissions.TeamsEdit, Permissions.ComplianceView,
        },
        AdminRole.ComplianceOfficer => new HashSet<string>(StringComparer.Ordinal)
        {
            Permissions.AuditView, Permissions.TenantView, Permissions.PoliciesView, Permissions.ComplianceView, Permissions.ComplianceEdit,
            Permissions.EDiscovery,
        },
        AdminRole.PlatformAdmin => Permissions.All,
        _ => new HashSet<string>(),
    };
}
