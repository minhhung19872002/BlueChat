using System.Security.Cryptography;
using System.Text;
using BlueChat.Infrastructure.Common;
using BlueID.AspNetCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Identity;

/// <summary>A token for a tab app's API (<c>aud = api://{clientId}</c>, <c>scp = access_as_user</c>) and when it expires.</summary>
public sealed record AppTabToken(string AccessToken, DateTimeOffset ExpiresAt);

/// <summary>
/// Tokens for the organisation's tab apps (T-213, D87), as BlueID contract 9.1 gives them: BlueChat trades the person's own token
/// (Token Exchange, no scope) for <c>api://{clientId}</c>. Like Teams, which "caches" the tab token "until it expires", one is kept per
/// person's token and app until a minute before it runs out; <c>app.preauthorization_changed</c> drops an app's tokens at once.
/// </summary>
public sealed class AppTabTokens(UserAccessToken token, IBlueIdTokenExchange exchange, IMemoryCache cache, TimeProvider clock, ILogger<AppTabTokens> log)
{
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(1);

    public async Task<AppTabToken> IssueAsync(string clientId, CancellationToken ct)
    {
        var mine = token.Value ?? throw AppException.Forbidden("app_sso_denied");
        var key = Key(clientId, mine);
        if (cache.TryGetValue(key, out AppTabToken? kept) && kept!.ExpiresAt - Margin > clock.GetUtcNow())
        {
            return kept;
        }

        ExchangedToken issued;
        try
        {
            issued = await exchange.ExchangeAsync(mine, "api://" + clientId, null, ct);
        }
        catch (BlueIdException error)
        {
            // invalid_target: the app has no API, does not pre-authorize BlueChat, is off or deleted; anything else is about the person.
            log.LogWarning(error, "BlueID refused a token for tab app {ClientId}", clientId);
            throw AppException.Forbidden(error.Message.Contains("invalid_target", StringComparison.Ordinal) ? "app_sso_not_configured" : "app_sso_denied");
        }

        var result = new AppTabToken(issued.AccessToken, issued.ExpiresAt);
        var keepUntil = issued.ExpiresAt - Margin;
        if (keepUntil > clock.GetUtcNow())
        {
            cache.Set(key, result, new MemoryCacheEntryOptions { AbsoluteExpiration = keepUntil }
                .AddExpirationToken(new Microsoft.Extensions.Primitives.CancellationChangeToken(Generation(clientId).Token)));
        }

        return result;
    }

    /// <summary>BlueID's <c>app.preauthorization_changed</c>: tokens kept for that app go.</summary>
    public void Forget(string clientId)
    {
        if (cache.TryGetValue(GenerationKey(clientId), out CancellationTokenSource? source))
        {
            cache.Remove(GenerationKey(clientId));
            source!.Cancel();
            source.Dispose();
        }
    }

    private CancellationTokenSource Generation(string clientId) =>
        cache.GetOrCreate(GenerationKey(clientId), entry => { entry.Priority = CacheItemPriority.NeverRemove; return new CancellationTokenSource(); })!;

    private static string GenerationKey(string clientId) => "bc:apptab:gen:" + clientId;

    // The person's token itself is never a key: its hash is.
    private static string Key(string clientId, string userToken) =>
        "bc:apptab:" + clientId + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(userToken)));
}
