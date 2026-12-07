using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace BlueChat.Infrastructure.Identity;

/// <summary>Who called <c>/blueadmin/v1</c>: BlueAdmin for an administrator, or BlueAdmin's own read-only token for one tenant.</summary>
/// <param name="IsApp">BlueAdmin's application token (role AdminCenter.Read, no person): status, summary and reports only.</param>
/// <param name="IsSupport">A BlueID support session (act.bid_support, BlueID contract 5.3): may read, may not change anything.</param>
public sealed record AdminCenterCaller(bool IsApp, bool IsSupport);

/// <summary>
/// BlueAdmin's product admin contract 1.0 (BlueAdmin docs/05, docs/00 D81): BlueAdmin shows and runs BlueChat's everyday
/// administration through <c>/blueadmin/v1</c>. Tokens: delegated with the scope <c>chat.admin</c> (BlueID contract 1.23, B-04), or
/// BlueAdmin's application token with the role <c>AdminCenter.Read</c> for one tenant (B-06). A <c>chat.admin</c> token opens nothing
/// else, and BlueChat's own tokens and web sessions never open <c>/blueadmin</c>.
/// </summary>
public static class AdminCenter
{
    public const string PathPrefix = "/blueadmin";
    public const string Version = "1.0";
    public const string VersionHeader = "BlueAdmin-Contract";
    public const string Scope = "chat.admin";
    public const string AppRole = "AdminCenter.Read";

    /// <summary>BlueID's administrator roles of the whole tenant (BlueID contract 1.22, claim bid_admin_roles).</summary>
    public const string BlueIdAdminRoles = "bid_admin_roles";

    /// <summary>The tenant's global administrator: counted as a BlueChat administrator here (contract 2.3).</summary>
    public const string GlobalAdminRole = "GLOBAL_ADMIN";

    private const string ItemKey = "bc.admincenter";

    public static bool IsPath(PathString path) => path.StartsWithSegments(PathPrefix, StringComparison.OrdinalIgnoreCase);

    public static AdminCenterCaller? Caller(HttpContext http) => http.Items.TryGetValue(ItemKey, out var v) ? v as AdminCenterCaller : null;

    internal static void SetCaller(HttpContext http, AdminCenterCaller caller) => http.Items[ItemKey] = caller;

    /// <summary>The BlueID tenant of BlueAdmin's application token (idtyp app, role AdminCenter.Read); null for any other token.</summary>
    public static string? AppTenant(ClaimsPrincipal p) =>
        p.FindFirstValue(BlueIdClaims.TokenSubjectType) == "app" && p.FindAll(BlueIdClaims.Roles).Any(c => c.Value == AppRole)
        && p.FindFirstValue(BlueIdClaims.Tenant) is { Length: > 0 } tid ? tid : null;

    /// <summary>BlueID 1.27's administrator role for BlueChat (contract 13.3); it grants no BlueID permission.</summary>
    public const string ChatAdminRole = "CHAT_ADMIN";

    public static bool IsGlobalAdmin(ClaimsPrincipal p) => p.FindAll(BlueIdAdminRoles).Any(c => c.Value == GlobalAdminRole);

    /// <summary>BlueID contract 5.3: a support session's token carries <c>act</c> with <c>bid_support = true</c>.</summary>
    public static bool IsSupportSession(ClaimsPrincipal p)
    {
        if (p.FindFirstValue("act") is not { Length: > 0 } act)
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(act);
            return doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("bid_support", out var s) || s.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return true; // someone acts for the person and we cannot tell who: no writes
        }
    }
}
