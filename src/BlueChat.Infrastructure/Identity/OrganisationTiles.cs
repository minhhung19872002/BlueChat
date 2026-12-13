using System.Text.Json;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using BlueID.AspNetCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Identity;

/// <summary>One of the organisation's custom app tiles, as BlueAdmin keeps them (its contract 2.5).</summary>
public sealed record OrganisationTile(string Id, string Name, string Url, string? Description, string? IconUrl);

/// <summary>
/// The organisation's custom app tiles (P-CHAT-15; BlueAdmin contract 2.5, BlueID contract 1.38 3.5): the person's token is exchanged
/// for a BlueAdmin token with <c>launcher.read</c>, then <c>GET {BlueAdmin}/api/launcher/tiles</c>. Tiles are kept an hour per
/// organisation. Anything going wrong — BlueAdmin not configured or not answering, a guest (BlueID refuses them the scope), a malformed
/// answer — gives no tiles: the apps page shows its own apps and nothing else, never an error.
/// </summary>
public sealed class OrganisationTiles(UserAccessToken token, ICurrentUser currentUser, IBlueIdTokenExchange exchange, IHttpClientFactory http,
    IMemoryCache cache, BcSettings settings, BlueChatDbContext db, ILogger<OrganisationTiles> log)
{
    public const string Scope = "launcher.read";

    /// <summary>The HTTP client BlueAdmin is called with.</summary>
    public const string HttpClientName = "bluechat.blueadmin";

    /// <summary>How long one organisation's tiles are kept (the contract allows up to an hour).</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromHours(1);

    /// <summary>How long a person BlueAdmin or BlueID turned away is not asked again.</summary>
    public static readonly TimeSpan KeepRefusal = TimeSpan.FromMinutes(5);

    /// <summary>At most this many tiles are shown (BlueAdmin keeps up to 24).</summary>
    public const int Max = 24;

    public async Task<IReadOnlyList<OrganisationTile>> ListAsync(CancellationToken ct)
    {
        if (settings.BlueAdminUrl is null || settings.BlueAdminResource is null || token.Value is not { } mine)
        {
            return [];
        }

        // Guests never get launcher.read (BlueID refuses them): they never read the organisation's kept tiles either.
        if (await db.Users.AsNoTracking().AnyAsync(user => user.Id == currentUser.UserId && user.IsGuest, ct))
        {
            return [];
        }

        var key = "bc.tiles:" + currentUser.TenantId;
        var refusedKey = "bc.tiles.refused:" + currentUser.UserId;
        if (cache.TryGetValue(key, out IReadOnlyList<OrganisationTile>? kept) && kept is not null)
        {
            return kept;
        }

        if (cache.TryGetValue(refusedKey, out _))
        {
            return [];
        }

        try
        {
            var admin = await exchange.ExchangeAsync(mine, settings.BlueAdminResource, Scope, ct);
            using var client = http.CreateClient(HttpClientName);
            client.Timeout = TimeSpan.FromSeconds(5);
            using var request = new HttpRequestMessage(HttpMethod.Get, settings.BlueAdminUrl + "/api/launcher/tiles");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", admin.AccessToken);
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                log.LogInformation("BlueAdmin did not give the custom tiles: {Status}", (int)response.StatusCode);
                cache.Set(refusedKey, true, KeepRefusal);
                return [];
            }

            var tiles = Parse(JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)).RootElement);
            cache.Set(key, tiles, Keep);
            return tiles;
        }
        catch (Exception error) when (error is BlueIdException or HttpRequestException or TaskCanceledException or JsonException
                                          or InvalidOperationException or KeyNotFoundException)
        {
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            log.LogInformation(error, "No custom tiles from BlueAdmin");
            cache.Set(refusedKey, true, KeepRefusal);
            return [];
        }
    }

    /// <summary>Reads <c>{ items: [...] }</c>, also inside the usual <c>{ data: ... }</c> envelope; only https tiles with a name are kept.</summary>
    public static IReadOnlyList<OrganisationTile> Parse(JsonElement root)
    {
        var body = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object ? data : root;
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("No items in BlueAdmin's answer.");
        }

        static string? Text(JsonElement item, string name) =>
            item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString() : null;
        static bool Https(string? url) => url is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
        return items.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object)
            .Select(item => (Id: Text(item, "id"), Name: Text(item, "name"), Url: Text(item, "url"), Description: Text(item, "description"), Icon: Text(item, "iconUrl")))
            .Where(item => item.Id is not null && item.Name is not null && Https(item.Url))
            .Take(Max)
            .Select(item => new OrganisationTile(item.Id!, item.Name!, item.Url!, item.Description, Https(item.Icon) ? item.Icon : null))
            .ToList();
    }
}
