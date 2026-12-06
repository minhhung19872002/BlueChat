using StackExchange.Redis;

namespace BlueChat.Infrastructure.Calls;

/// <summary>
/// Wrong codes and passcodes from people without an account (BUG-078): each try costs a PBKDF2 hash, and codes of webinars
/// are public. Per client address 10 wrong tries in 15 minutes, per meeting 100 in an hour; past that the door says 429
/// before any hashing. Counted in Valkey, shared by every API node.
/// </summary>
public sealed class GuestJoinLimit(IConnectionMultiplexer valkey, TimeProvider clock)
{
    public static readonly (TimeSpan Window, int Limit) PerAddress = (TimeSpan.FromMinutes(15), 10);
    public static readonly (TimeSpan Window, int Limit) PerMeeting = (TimeSpan.FromHours(1), 100);

    private string Key(string what, string id, TimeSpan window) =>
        $"bc:guest-fail:{what}:{id}:{clock.GetUtcNow().ToUnixTimeSeconds() / (long)window.TotalSeconds}";

    /// <summary>Whether this address (and this meeting, when known) may still try.</summary>
    public async Task<bool> MayTryAsync(string? clientAddress, Guid? meetingId)
    {
        var db = valkey.GetDatabase();
        if (clientAddress is not null && (long?)await db.StringGetAsync(Key("ip", clientAddress, PerAddress.Window)) >= PerAddress.Limit)
        {
            return false;
        }

        return meetingId is not { } id || ((long?)await db.StringGetAsync(Key("meeting", id.ToString("N"), PerMeeting.Window)) ?? 0) < PerMeeting.Limit;
    }

    public async Task FailedAsync(string? clientAddress, Guid? meetingId)
    {
        var db = valkey.GetDatabase();
        if (clientAddress is not null)
        {
            await CountAsync(db, Key("ip", clientAddress, PerAddress.Window), PerAddress.Window);
        }

        if (meetingId is { } id)
        {
            await CountAsync(db, Key("meeting", id.ToString("N"), PerMeeting.Window), PerMeeting.Window);
        }
    }

    private static async Task CountAsync(IDatabase db, string key, TimeSpan window)
    {
        if (await db.StringIncrementAsync(key) == 1)
        {
            await db.KeyExpireAsync(key, window + TimeSpan.FromSeconds(1));
        }
    }
}
