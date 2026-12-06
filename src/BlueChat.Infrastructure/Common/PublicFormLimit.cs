using StackExchange.Redis;

namespace BlueChat.Infrastructure.Common;

/// <summary>
/// Limits for forms anyone can send without signing in that make BlueChat send mail (webinar registration, docs/00 D60):
/// per client address and per e-mail address, counted in Valkey so every API node shares them. Keeps BlueChat from being
/// used to flood someone's mailbox or to fill a webinar with made-up people.
/// </summary>
public sealed class PublicFormLimit(IConnectionMultiplexer valkey, TimeProvider clock)
{
    public static readonly (TimeSpan Window, int Limit) PerAddress = (TimeSpan.FromHours(1), 10);
    public static readonly (TimeSpan Window, int Limit) PerEmail = (TimeSpan.FromDays(1), 3);

    /// <summary>Counts one sending; false when either limit is already reached.</summary>
    public async Task<bool> TryTakeAsync(string form, string? clientAddress, string email)
    {
        // No client address only in-process (tests); behind Kestrel there always is one.
        var ok = clientAddress is null || await TakeAsync($"bc:form:{form}:ip:{clientAddress}", PerAddress);
        return await TakeAsync($"bc:form:{form}:email:{email.ToLowerInvariant()}", PerEmail) && ok;
    }

    private async Task<bool> TakeAsync(string key, (TimeSpan Window, int Limit) rule)
    {
        var db = valkey.GetDatabase();
        var bucket = clock.GetUtcNow().ToUnixTimeSeconds() / (long)rule.Window.TotalSeconds;
        var full = $"{key}:{bucket}";
        var count = await db.StringIncrementAsync(full);
        if (count == 1)
        {
            await db.KeyExpireAsync(full, rule.Window + TimeSpan.FromSeconds(1));
        }

        return count <= rule.Limit;
    }
}
