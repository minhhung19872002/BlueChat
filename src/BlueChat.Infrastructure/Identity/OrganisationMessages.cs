using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Persistence;
using BlueID.AspNetCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Identity;

/// <summary>A short message the organisation's administrators wrote for its people, as BlueAdmin keeps it (its contract 2.6).</summary>
public sealed record OrganisationMessage(string Id, string Title, string? Body, string? ButtonText, string? ButtonUrl, bool Urgent, DateTimeOffset? EndAt);

/// <summary>
/// The organisation's messages for the signed-in person (P-CHAT-18; BlueAdmin contract 2.6), read with the same <c>launcher.read</c>
/// token as the custom tiles. BlueAdmin has already chosen them for this person, so they are kept per person, five minutes. Anything
/// going wrong gives no messages, and what happened to a message is told once and forgotten when BlueAdmin does not answer.
/// </summary>
public sealed class OrganisationMessages(UserAccessToken token, ICurrentUser currentUser, IBlueIdTokenExchange exchange, IHttpClientFactory http,
    IMemoryCache cache, BcSettings settings, BlueChatDbContext db, TimeProvider clock, ILogger<OrganisationMessages> log)
{
    public const int Max = 5;

    /// <summary>The longest the contract allows.</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    /// <summary>What a person can do with a message, as the contract names it.</summary>
    public static readonly IReadOnlyList<string> Events = ["SHOWN", "CLICKED", "DISMISSED"];

    public async Task<IReadOnlyList<OrganisationMessage>> ListAsync(CancellationToken ct)
    {
        var locale = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "vi" ? "vi" : "en";
        var key = Key(locale);
        if (!cache.TryGetValue(key, out IReadOnlyList<OrganisationMessage>? kept) || kept is null)
        {
            kept = await AskAsync(HttpMethod.Get, "?product=CHAT&locale=" + locale, null,
                async response => Parse(JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)).RootElement), ct) ?? [];
            cache.Set(key, kept, Keep);
        }

        var now = clock.GetUtcNow();
        return kept.Where(message => message.EndAt is not { } end || end > now).ToList();
    }

    /// <summary>Tells BlueAdmin the message was shown, its button used, or that the person closed it (it then comes back in no product).</summary>
    public async Task ReportAsync(string id, string what, CancellationToken ct)
    {
        if (what == "DISMISSED")
        {
            foreach (var locale in (string[])["vi", "en"])
            {
                if (cache.TryGetValue(Key(locale), out IReadOnlyList<OrganisationMessage>? kept) && kept is not null)
                {
                    cache.Set(Key(locale), (IReadOnlyList<OrganisationMessage>)kept.Where(message => message.Id != id).ToList(), Keep);
                }
            }
        }

        await AskAsync<object>(HttpMethod.Post, "/" + Uri.EscapeDataString(id) + "/events", new { product = "CHAT", @event = what }, _ => Task.FromResult<object?>(null), ct);
    }

    private string Key(string locale) => $"bc.orgmessages:{currentUser.UserId}:{locale}";

    private async Task<T?> AskAsync<T>(HttpMethod method, string path, object? body, Func<HttpResponseMessage, Task<T?>> read, CancellationToken ct)
        where T : class
    {
        if (settings.BlueAdminUrl is null || settings.BlueAdminResource is null || token.Value is not { } mine
            || await db.Users.AsNoTracking().AnyAsync(user => user.Id == currentUser.UserId && user.IsGuest, ct))
        {
            return null;
        }

        try
        {
            var admin = await exchange.ExchangeAsync(mine, settings.BlueAdminResource, OrganisationTiles.Scope, ct);
            using var client = http.CreateClient(OrganisationTiles.HttpClientName);
            client.Timeout = Wait;
            using var request = new HttpRequestMessage(method, settings.BlueAdminUrl + "/api/launcher/messages" + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", admin.AccessToken);
            request.Content = body is null ? null : JsonContent.Create(body);
            using var response = await client.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
            {
                return await read(response);
            }

            log.LogInformation("BlueAdmin did not answer about the organisation's messages: {Status}", (int)response.StatusCode);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is BlueIdException or HttpRequestException or TaskCanceledException or JsonException
                                          or InvalidOperationException or KeyNotFoundException)
        {
            log.LogInformation(error, "No organisation messages from BlueAdmin");
        }

        return null;
    }

    /// <summary>Reads <c>{ items: [...] }</c>, also inside <c>{ data: ... }</c>; a button without an https address is dropped, the message kept.</summary>
    public static IReadOnlyList<OrganisationMessage> Parse(JsonElement root)
    {
        var body = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object ? data : root;
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("No items in BlueAdmin's answer.");
        }

        static string? Text(JsonElement item, string name) =>
            item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString() : null;
        var shown = new List<OrganisationMessage>();
        foreach (var item in items.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object).Take(Max))
        {
            if (Text(item, "id") is not { } id || Text(item, "title") is not { } title)
            {
                continue;
            }

            var (text, url) = (Text(item, "buttonText"), Text(item, "buttonUrl"));
            var button = text is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
            shown.Add(new OrganisationMessage(id, title, Text(item, "body"), button ? text : null, button ? url : null,
                item.TryGetProperty("urgent", out var urgent) && urgent.ValueKind == JsonValueKind.True,
                DateTimeOffset.TryParse(Text(item, "endAt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var end) ? end : null));
        }

        return shown;
    }
}
