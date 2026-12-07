using System.Net;
using System.Text.Json;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueID.AspNetCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Identity;

/// <summary>What two organisations allow each other (BlueID contract 1.26, 4.6), as seen from one of them.</summary>
public sealed record CrossTenantAccess(string PartnerTenantId, string? PartnerName, bool ExternalOutbound, bool ExternalInbound,
    bool DirectOutbound = false, bool DirectInbound = false);

/// <summary>A person of another organisation BlueID found by e-mail address (contract 4.6).</summary>
public sealed record ExternalPerson(string Subject, string TenantId, string DisplayName, string? Mail, CrossTenantAccess Access);

/// <summary>
/// External access (T-239, docs/00 D88): BlueID decides whether people of two organisations may chat — both must allow it, and a suspended
/// organisation allows nothing. Answers are read with the organisation's own directory token and kept for five minutes on this node;
/// <c>tenant.cross_tenant_changed</c> drops them all at once.
/// </summary>
public sealed class ExternalAccess(BlueIdTokenClient tokens, IHttpClientFactory http, BcSettings settings, IMemoryCache cache, ILogger<ExternalAccess> log)
{
    private const string GenerationKey = "bc:xaccess:gen";
    private static readonly TimeSpan Keep = TimeSpan.FromMinutes(5);

    /// <summary>The pair (<paramref name="tenantId"/>, <paramref name="partnerTenantId"/>), both BlueID tenant ids; null when BlueID knows no such partner.</summary>
    public async Task<CrossTenantAccess?> BetweenAsync(string tenantId, string partnerTenantId, CancellationToken ct)
    {
        var key = "bc:xaccess:" + tenantId + ":" + partnerTenantId;
        if (cache.TryGetValue(key, out CrossTenantAccess? kept))
        {
            return kept;
        }

        var (status, body) = await GetAsync(tenantId, "/directory/v1/crossTenantAccess/" + Uri.EscapeDataString(partnerTenantId), ct);
        if (status == HttpStatusCode.NotFound || status == HttpStatusCode.BadRequest)
        {
            return null;
        }

        if (status != HttpStatusCode.OK)
        {
            throw new AppException(503, "external_access_unavailable");
        }

        var access = Read(body);
        cache.Set(key, access, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = Keep }
            .AddExpirationToken(new Microsoft.Extensions.Primitives.CancellationChangeToken(Generation().Token)));
        return access;
    }

    /// <summary>Finds a member of another organisation by e-mail address, if this organisation may reach out to theirs.</summary>
    public async Task<ExternalPerson> FindAsync(string tenantId, string address, CancellationToken ct)
    {
        var (status, body) = await GetAsync(tenantId, "/directory/v1/external/users/by-address?address=" + Uri.EscapeDataString(address), ct);
        switch (status)
        {
            case HttpStatusCode.OK:
                var access = body.GetProperty("access");
                var partner = body.GetProperty("tenantId").GetString()!;
                return new ExternalPerson(body.GetProperty("id").GetString()!, partner,
                    body.TryGetProperty("displayName", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString()! : address,
                    body.TryGetProperty("mail", out var mail) && mail.ValueKind == JsonValueKind.String ? mail.GetString() : null,
                    new CrossTenantAccess(partner, null, Flag(access, "externalAccess", "outbound"), Flag(access, "externalAccess", "inbound"),
                        Flag(access, "directConnect", "outbound"), Flag(access, "directConnect", "inbound")));
            case HttpStatusCode.Forbidden:
                throw AppException.Forbidden("external_access_blocked");
            case HttpStatusCode.NotFound or HttpStatusCode.BadRequest:
                throw AppException.NotFound("external_user_not_found");
            default:
                throw new AppException(503, "external_access_unavailable");
        }
    }

    /// <summary>BlueID's <c>tenant.cross_tenant_changed</c>: every answer kept on this node goes.</summary>
    public void Forget()
    {
        if (cache.TryGetValue(GenerationKey, out CancellationTokenSource? source))
        {
            cache.Remove(GenerationKey);
            source!.Cancel();
            source.Dispose();
        }
    }

    private CancellationTokenSource Generation() =>
        cache.GetOrCreate(GenerationKey, entry => { entry.Priority = CacheItemPriority.NeverRemove; return new CancellationTokenSource(); })!;

    private async Task<(HttpStatusCode Status, JsonElement Body)> GetAsync(string tenantId, string path, CancellationToken ct)
    {
        string token;
        try
        {
            token = await tokens.GetAsync(settings.BlueIdAuthority + "/directory", "directory.read.all", tenantId, ct);
        }
        catch (BlueIdException error)
        {
            log.LogWarning(error, "BlueID refused a directory token for external access");
            throw new AppException(503, "external_access_unavailable");
        }

        using var client = http.CreateClient(BlueIdDefaults.HttpClient);
        using var request = new HttpRequestMessage(HttpMethod.Get, settings.BlueIdAuthority + path);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        JsonElement body = default;
        try
        {
            using var doc = JsonDocument.Parse(text.Length > 0 ? text : "{}");
            body = doc.RootElement.TryGetProperty("data", out var data) ? data.Clone() : doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            // Not BlueID's envelope (a proxy's page): judged by the status alone.
        }

        if (!response.IsSuccessStatusCode)
        {
            log.LogInformation("BlueID answered {Status} for external access", (int)response.StatusCode);
        }

        return (response.StatusCode, body);
    }

    private static CrossTenantAccess Read(JsonElement body) => new(body.GetProperty("partnerTenantId").GetString()!,
        body.TryGetProperty("partnerName", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null,
        Flag(body, "externalAccess", "outbound"), Flag(body, "externalAccess", "inbound"),
        Flag(body, "directConnect", "outbound"), Flag(body, "directConnect", "inbound"));

    private static bool Flag(JsonElement body, string group, string direction) =>
        body.TryGetProperty(group, out var g) && g.ValueKind == JsonValueKind.Object && g.TryGetProperty(direction, out var v) && v.ValueKind == JsonValueKind.True;
}
