using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueID.AspNetCore;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Identity;

/// <summary>The BlueID access token of the person making this request: the bearer token, or the web session's (set while the
/// session cookie is checked). Null for anything else (jobs, events).</summary>
public sealed class UserAccessToken(IHttpContextAccessor http)
{
    public const string Item = "bc.blueid.access_token";

    public string? Value
    {
        get
        {
            var ctx = http.HttpContext;
            if (ctx?.Items[Item] is string session)
            {
                return session;
            }

            var auth = ctx?.Request.Headers.Authorization.FirstOrDefault();
            return auth is not null && auth.StartsWith("Bearer ", StringComparison.Ordinal) ? auth["Bearer ".Length..] : null;
        }
    }
}

/// <summary>A guest BlueID made (or already had) for an invitation: <see cref="Subject"/> is the guest's <c>sub</c> at once.</summary>
public sealed record InvitedGuest(string Subject, string Mail, string DisplayName, bool Existing);

/// <summary>
/// Invites a guest to the organisation through BlueID as the person asking (contract 1.26, 4.1, BlueChat's R1): their token is
/// exchanged for a directory token with <c>directory.guests.invite</c>, then <c>POST /directory/v1/guests/invitations</c>. BlueID
/// checks the organisation's invitation policy, domains and cross-tenant settings for that person; its refusals come back as
/// BlueChat errors with the same codes.
/// </summary>
public sealed class GuestInvitations(UserAccessToken token, IBlueIdTokenExchange exchange, IHttpClientFactory http, BcSettings settings,
    ILogger<GuestInvitations> log)
{
    public const string Scope = "directory.guests.invite";

    private static readonly HashSet<string> Refusals = new(StringComparer.Ordinal)
    {
        "guest_invitations_disabled", "guest_invitation_not_allowed", "guest_domain_not_allowed", "cross_tenant_blocked",
    };

    public async Task<InvitedGuest> InviteAsync(string email, string? displayName, CancellationToken ct)
    {
        var mine = token.Value ?? throw AppException.Forbidden("guest_invitation_not_allowed");
        ExchangedToken directory;
        try
        {
            directory = await exchange.ExchangeAsync(mine, settings.BlueIdAuthority + "/directory", Scope, ct);
        }
        catch (BlueIdException error)
        {
            log.LogWarning(error, "BlueID refused the directory token for a guest invitation");
            throw AppException.Forbidden("guest_invitation_not_allowed");
        }

        using var client = http.CreateClient(BlueIdDefaults.HttpClient);
        using var request = new HttpRequestMessage(HttpMethod.Post, settings.BlueIdAuthority + "/directory/v1/guests/invitations")
        {
            Content = JsonContent.Create(new { email, displayName }),
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", directory.AccessToken);
        using var response = await client.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        JsonElement body = default;
        try
        {
            body = text.Length > 0 ? JsonDocument.Parse(text).RootElement : default;
        }
        catch (JsonException)
        {
            // Not BlueID's envelope (a proxy's page): treated as a refusal below.
        }

        if (response.IsSuccessStatusCode && body.ValueKind == JsonValueKind.Object && body.TryGetProperty("data", out var data))
        {
            return new InvitedGuest(data.GetProperty("id").GetString()!, data.GetProperty("mail").GetString() ?? email,
                data.TryGetProperty("displayName", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString()! : email,
                data.TryGetProperty("existing", out var existing) && existing.ValueKind == JsonValueKind.True);
        }

        var code = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array
            && errors.GetArrayLength() > 0 && errors[0].TryGetProperty("code", out var c) ? c.GetString() : null;
        log.LogWarning("BlueID refused a guest invitation: {Status} {Code}", (int)response.StatusCode, code);
        throw response.StatusCode switch
        {
            HttpStatusCode.Conflict when code == "guest_is_member" => AppException.Conflict("guest_is_member"),
            HttpStatusCode.TooManyRequests => new AppException(429, "guest_invitations_rate_limited"),
            HttpStatusCode.Forbidden when code is not null && Refusals.Contains(code) => AppException.Forbidden(code),
            HttpStatusCode.BadRequest => AppException.BadRequest("guest_email_invalid"),
            _ => AppException.Forbidden("guest_invitation_not_allowed"),
        };
    }
}
