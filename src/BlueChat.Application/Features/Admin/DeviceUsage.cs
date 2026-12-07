using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace BlueChat.Application.Features.Admin;

/// <summary>
/// Which kinds of client people use (T-241, spec 10.2 "thiết bị"). Microsoft Learn "Microsoft Teams device usage report" (updated
/// 2026-06-15, read 2026-12-07): per person, whether they "was active in the Teams desktop client on a Windows-based computer", "in
/// the Teams web client", on iOS, Android and others. BlueChat's clients are the Windows app, the web app in a browser, and the web app
/// on a phone (Android, iOS). One row per person, day (UTC) and kind, written once a day from an active heartbeat.
/// </summary>
public sealed class DeviceUsage(BlueChatDbContext db, ICurrentUser currentUser, IMemoryCache cache, TimeProvider clock)
{
    public static ClientPlatform? Parse(string? platform) => platform switch
    {
        "windows" => ClientPlatform.Windows,
        "web" => ClientPlatform.Web,
        "android" => ClientPlatform.Android,
        "ios" => ClientPlatform.Ios,
        _ => null,
    };

    public static string Name(ClientPlatform platform) => platform switch
    {
        ClientPlatform.Windows => "windows",
        ClientPlatform.Web => "web",
        ClientPlatform.Android => "android",
        _ => "ios",
    };

    public async Task RecordAsync(ClientPlatform platform, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        // Heartbeats come every 30 seconds: this node writes the day's row once (the database keeps one anyway).
        var key = $"bc:device:{currentUser.UserId}:{day:yyyyMMdd}:{platform}";
        if (cache.TryGetValue(key, out _))
        {
            return;
        }

        var name = platform.ToString();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO admin.device_activity (id, tenant_id, user_id, day, platform, created_at, created_by, updated_at, updated_by)
            VALUES ({Guid.CreateVersion7()}, {currentUser.TenantId}, {currentUser.UserId}, {day}, {name}, {now}, {currentUser.UserId}, {now}, {currentUser.UserId})
            ON CONFLICT (tenant_id, user_id, day, platform) DO NOTHING
            """, ct);
        cache.Set(key, true, TimeSpan.FromHours(25));
    }
}
