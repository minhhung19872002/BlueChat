using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using BlueChat.Infrastructure.Storage;
using BlueChat.Media;
using BlueChat.Media.Recording;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Calls;

/// <summary>
/// A live town hall kept so that its audience can rewind (T-1020, docs/00 D158): a recorder keeps what the audience got from the start of the event until
/// it ends or is restarted, and deletes it then. Without a recorder there is nothing to rewind to, and the event goes on as usual.
/// </summary>
public sealed class Rewinds(BlueChatDbContext db, MediaNodes nodes, Recorders recorders, CallTicketKeys keys, IPolicyResolver policies, BcSettings settings,
    IServiceScopeFactory scopes, TimeProvider clock, ILogger<Rewinds> log, IObjectStore? store = null)
{
    /// <summary>How long one part is: about how far behind the event one can rewind at the least.</summary>
    public const int PartSeconds = 20;

    /// <summary>A recorder deletes what it kept as soon as it is over; what is still there after this was left by one that went away.</summary>
    public static readonly TimeSpan LeftBehindAfter = TimeSpan.FromMinutes(2);

    /// <summary>Starts keeping the event, unless it is kept already. Runs in the event's organisation.</summary>
    public async Task<bool> StartAsync(Call call, Meeting meeting, CancellationToken ct)
    {
        if (store is null || meeting.Type != MeetingType.TownHall || meeting.EventStartedAt is null || call.State == CallState.Ended
            || await db.Rewinds.AnyAsync(r => r.CallId == call.Id && r.EndedAt == null, ct)
            || await recorders.PickAsync() is not { } recorder || await nodes.FindAsync(call.NodeId) is not { RecordUrl: not null } node
            // An organisation that has its town halls not recorded has nothing of them kept, not even while they last.
            || !(await policies.EventsAsync(meeting.OrganizerId, ct)).RecordingForTownhall)
        {
            return false;
        }

        var rewind = new Rewind { CallId = call.Id, RecorderId = recorder.Id };
        db.Rewinds.Add(rewind);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error))
        {
            db.Entry(rewind).State = EntityState.Detached; // started at the same moment elsewhere
            return false;
        }

        var now = clock.GetUtcNow();
        var ticket = await keys.SignAsync(new CallTicketClaims(call.Id, call.TenantId, rewind.Id, "Recorder", CallPermissions.Record | CallPermissions.AsAudience,
            node.Id, now.ToUnixTimeSeconds(), now.Add(CallTicket.Lifetime).ToUnixTimeSeconds(), Guid.NewGuid().ToString("N")));
        await recorders.SendAsync(recorder.Id, new RecorderCommand(RecorderProtocol.Version, RecorderAction.Start, rewind.Id, call.TenantId, call.Id,
            node.RecordUrl, ticket, PartSeconds: PartSeconds));
        return true;
    }

    /// <summary>The event is over or starts again: nobody reads it from now on, and the recorder deletes it.</summary>
    public async Task StopAsync(Guid callId, CancellationToken ct)
    {
        foreach (var rewind in await db.Rewinds.Where(r => r.CallId == callId && r.EndedAt == null).ToListAsync(ct))
        {
            rewind.EndedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            await recorders.SendAsync(rewind.RecorderId, StopCommand(rewind));
        }
    }

    /// <summary>Across organisations: live events not kept yet (their room opened after the start, or no recorder was free then), and what is over and
    /// not gone yet.</summary>
    public async Task SweepAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (store is null)
        {
            return;
        }

        db.ChangeTracker.Clear();
        if (await recorders.PickAsync() is not null)
        {
            var live = await (from m in db.Meetings.IgnoreQueryFilters()
                              join c in db.Calls.IgnoreQueryFilters() on m.ConversationId equals c.ConversationId
                              where m.Type == MeetingType.TownHall && m.EventStartedAt != null && m.DeletedAt == null && c.DeletedAt == null
                                  && c.State != CallState.Ended && !db.Rewinds.IgnoreQueryFilters().Any(r => r.CallId == c.Id && r.EndedAt == null)
                              orderby c.CreatedAt
                              select new { c.Id, c.TenantId, MeetingId = m.Id }).Take(50).ToListAsync(ct);
            foreach (var one in live)
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredService<JobIdentity>().ActForTenantAsync(one.TenantId, ct) == ResolveFailure.None)
                {
                    var own = scope.ServiceProvider.GetRequiredService<BlueChatDbContext>();
                    await scope.ServiceProvider.GetRequiredService<Rewinds>().StartAsync(await own.Calls.SingleAsync(c => c.Id == one.Id, ct),
                        await own.Meetings.SingleAsync(m => m.Id == one.MeetingId, ct), ct);
                }
            }
        }

        // A call that ended some other way than through CallEndings.
        var orphans = await db.Rewinds.IgnoreQueryFilters().Where(r => r.EndedAt == null
            && !db.Calls.IgnoreQueryFilters().Any(c => c.Id == r.CallId && c.State != CallState.Ended && c.DeletedAt == null)).Take(50).ToListAsync(ct);
        foreach (var orphan in orphans)
        {
            orphan.EndedAt = now;
        }

        await db.SaveChangesAsync(ct);
        foreach (var over in await db.Rewinds.IgnoreQueryFilters().AsNoTracking().Where(r => r.EndedAt != null).OrderBy(r => r.EndedAt).Take(50).ToListAsync(ct))
        {
            if (over.EndedAt > now - LeftBehindAfter)
            {
                await recorders.SendAsync(over.RecorderId, StopCommand(over)); // said again: a message to a recorder can be missed
                continue;
            }

            try
            {
                await ForgetAsync(over, ct);
                await db.Rewinds.IgnoreQueryFilters().Where(r => r.Id == over.Id).ExecuteDeleteAsync(ct);
            }
            catch (HttpRequestException error)
            {
                log.LogWarning(error, "What was kept of call {Call} for rewinding could not be deleted yet", over.CallId);
            }
        }
    }

    /// <summary>What can be rewound to now; null while no part is stored.</summary>
    public async Task<RewindIndex?> IndexAsync(Rewind rewind, CancellationToken ct) => await ReadAsync<RewindIndex>(rewind, RewindIndex.File, ct);

    public static string KeyOf(Rewind rewind, string file) => RecorderProtocol.ObjectKey(rewind.TenantId, rewind.Id, file);

    /// <summary>Deletes what a recorder left behind: the parts its index names and the one it may have been storing, the index last.</summary>
    private async Task ForgetAsync(Rewind rewind, CancellationToken ct)
    {
        var index = await IndexAsync(rewind, ct);
        var numbers = index?.Parts.Select(p => p.Number).ToList() ?? [];
        numbers.Add(numbers.Count == 0 ? 0 : numbers.Max() + 1);
        foreach (var number in numbers)
        {
            if (await ReadAsync<RecordingManifest>(rewind, $"part-{number}/manifest.json", ct) is { } manifest)
            {
                foreach (var stream in manifest.Streams)
                {
                    await store!.DeleteAsync(settings.RecordingsBucket, KeyOf(rewind, $"part-{number}/{stream.File}"), ct);
                }

                await store!.DeleteAsync(settings.RecordingsBucket, KeyOf(rewind, $"part-{number}/manifest.json"), ct);
            }
        }

        await store!.DeleteAsync(settings.RecordingsBucket, KeyOf(rewind, RewindIndex.File), ct);
    }

    private async Task<T?> ReadAsync<T>(Rewind rewind, string file, CancellationToken ct) where T : class
    {
        if (store is null || await store.GetAsync(settings.RecordingsBucket, KeyOf(rewind, file), ct) is not { } found)
        {
            return null;
        }

        await using (found)
        {
            return await JsonSerializer.DeserializeAsync<T>(found.Content, RecorderProtocol.Json, ct);
        }
    }

    private static RecorderCommand StopCommand(Rewind rewind) =>
        new(RecorderProtocol.Version, RecorderAction.Stop, rewind.Id, rewind.TenantId, rewind.CallId);
}
