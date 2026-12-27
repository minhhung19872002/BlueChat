using System.Globalization;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Activity;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Calls;

/// <summary>
/// How a call ends (T-133, docs/00 D34): the call row closes, people who never answered become "missed" (activity item and
/// push), and the chat gets one call message: missed, declined, or ended with its duration. Runs as the caller.
/// </summary>
public sealed class CallEndings(BlueChatDbContext db, IMessageStore store, ActivityFeed activity, IUserEventPublisher events, Recorders recorders,
    Rewinds rewinds, TimeProvider clock)
{
    public const string Missed = "call.missed";
    public const string Declined = "call.declined";
    public const string Ended = "call.ended";

    public Task EndAsync(Call call, string how, CancellationToken ct) => EndAsync(call, how, clock.GetUtcNow(), ct);

    public async Task EndAsync(Call call, string how, DateTimeOffset now, CancellationToken ct)
    {
        // An emptied call ended when the node last saw someone in it, not when the sweep noticed.
        var endedAt = how == Ended && call.LastOccupiedAt is { } seen && seen < now ? seen : now;
        List<Guid> missed = [];
        try
        {
            var duration = call.AnsweredAt is { } answered ? ((int)Math.Max(0, (endedAt - answered).TotalSeconds)).ToString(CultureInfo.InvariantCulture) : null;
            await store.StoreSystemAsync(call.ConversationId, new SystemEvent(how, call.StartedBy, [], duration), async sequence =>
            {
                // Under the conversation lock of the message sequence: a second ending of the same call sees it ended.
                var row = await db.Calls.SingleAsync(c => c.Id == call.Id, ct);
                if (row.State == CallState.Ended)
                {
                    throw new CallAlreadyEndedException();
                }

                row.State = CallState.Ended;
                row.EndedAt = endedAt;
                var pending = await db.CallParticipants.Where(p => p.CallId == call.Id && p.Response == CallResponse.Pending).ToListAsync(ct);
                foreach (var participant in pending)
                {
                    participant.Response = CallResponse.Missed;
                    missed.Add(participant.UserId);
                    activity.MissedCall(participant.UserId, call.StartedBy, call.ConversationId);
                }

                // Whoever was in the call knows it is over: its line does not make a chat they had read unread (BUG-325).
                await db.ConversationMembers.Where(m => m.ConversationId == call.ConversationId && m.LastReadSequence == sequence - 1
                        && db.CallParticipants.Any(p => p.CallId == call.Id && p.UserId == m.UserId && p.Response == CallResponse.Joined))
                    .ExecuteUpdateAsync(update => update.SetProperty(m => m.LastReadSequence, sequence), ct);

                call.State = CallState.Ended;
                call.EndedAt = endedAt;
            }, ct);
        }
        catch (CallAlreadyEndedException)
        {
            activity.Discard();
            db.ChangeTracker.Clear();
            return;
        }

        await activity.PublishAsync(ct);
        // Those brought into the meeting while it went on are out of its chat now that it is over (T-554): the sweep ends them.
        await db.ConversationMembers.Where(m => m.ConversationId == call.ConversationId && m.UntilCallEnds && m.LeftAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(m => m.AccessEndsAt, endedAt).SetProperty(m => m.UntilCallEnds, false), ct);
        // "Meet now" was put in the calendar for a guessed time: it was over when its call was, so nobody is still "in a meeting" (BUG-212).
        await db.Meetings.Where(m => m.ConversationId == call.ConversationId && m.Instant && m.StartAt < endedAt && m.EndAt > endedAt)
            .ExecuteUpdateAsync(update => update.SetProperty(m => m.EndAt, endedAt), ct);
        // A recording still going stops with the call (the node closes the recorder's socket too; this tells it at once).
        foreach (var recording in await db.Recordings.Where(r => r.CallId == call.Id && r.Status == RecordingStatus.Recording).ToListAsync(ct))
        {
            recording.Status = RecordingStatus.Stopping;
            recording.EndedAt = endedAt;
            await recorders.SendAsync(recording.RecorderId, new BlueChat.Media.Recording.RecorderCommand(BlueChat.Media.Recording.RecorderProtocol.Version,
                BlueChat.Media.Recording.RecorderAction.Stop, recording.Id, recording.TenantId, call.Id));
        }

        // Nothing of a town hall kept for rewinding outlives it (T-1020).
        await rewinds.StopAsync(call.Id, ct);

        // Whoever the node still had in the room left when the call ended (attendance, T-176); tracked, so the meeting's call events tell
        // each departure (docs/00 D90).
        foreach (var stretch in await db.CallAttendance.Where(a => a.CallId == call.Id && a.LeftAt == null).ToListAsync(ct))
        {
            stretch.LeftAt = endedAt;
        }

        await db.SaveChangesAsync(ct);
        var members = await db.ConversationMembers.AsNoTracking().Where(m => m.ConversationId == call.ConversationId && m.LeftAt == null)
            .Select(m => m.UserId).ToListAsync(ct);
        var payload = JsonSerializer.SerializeToElement(new { callId = call.Id, conversationId = call.ConversationId, how, missed }, ValkeyUserEventPublisher.Json);
        // Stand-ins hear it in their own organisation (T-239, T-073).
        var homes = await Identity.SharedChannelGuests.HomesAsync(db, members, ct);
        await events.PublishManyAsync(members.Select(userId => homes.TryGetValue(userId, out var home)
            ? new UserEvent(Guid.CreateVersion7(), home.TenantId, home.UserId, "call.ended", payload, now)
            : new UserEvent(Guid.CreateVersion7(), call.TenantId, userId, "call.ended", payload, now)).ToList(), ct);
        // A channel meeting's post says its room is closed: the channel's readers reload it, not only those in the thread (BUG-122).
        await ChannelPostNotice.PublishAsync(db, events, call.TenantId, call.ConversationId, now, ct);
    }

    private sealed class CallAlreadyEndedException : Exception;
}

/// <summary>
/// Ends calls nobody answered in 30 s (missed) and answered calls the media node has reported empty for 30 s (docs/00 D34).
/// Several API nodes may sweep at once: ending takes the chat's message lock and a call ends only once (CallEndings).
/// </summary>
public sealed class CallSweep(BlueChatDbContext db, MediaNodes nodes, IServiceScopeFactory scopes)
{
    public static readonly TimeSpan RingFor = TimeSpan.FromSeconds(30);

    /// <summary>One pass at a time in this process: whoever changes what the nodes report and sweeps right after (a test acting
    /// as a node) is not interleaved with the timer's pass, which would record arrivals and departures at its own time (BUG-088).</summary>
    public static readonly SemaphoreSlim OnePass = new(1, 1);
    public static readonly TimeSpan EmptyFor = TimeSpan.FromSeconds(30);

    /// <summary>How long a call or meeting lasts at most (T-663; Microsoft Learn "Meetings and events feature comparison", updated 2026-09-17,
    /// read 2026-12-15: Duration "30 hours" for meetings and events); then it ends for everyone.</summary>
    public static readonly TimeSpan MaxLength = TimeSpan.FromHours(30);

    /// <summary>A parked call nobody picked up "within 5 minutes" rings again (T-535): the one who parked it, as a call to answer.</summary>
    public static readonly TimeSpan ParkedFor = TimeSpan.FromMinutes(5);

    private async Task RingParkerAgainAsync(Call call, CancellationToken ct)
    {
        if (call.ParkedBy is not { } parker)
        {
            return;
        }

        await using var scope = scopes.CreateAsyncScope();
        if (await scope.ServiceProvider.GetRequiredService<JobIdentity>().ActAsAsync(call.TenantId, parker, ct) != ResolveFailure.None)
        {
            return;
        }

        var scoped = scope.ServiceProvider.GetRequiredService<BlueChatDbContext>();
        var tracked = await scoped.Calls.SingleAsync(c => c.Id == call.Id, ct);
        tracked.ParkCode = null;
        tracked.ParkedBy = null;
        tracked.ParkedAt = null;
        await scoped.CallParticipants.Where(p => p.CallId == call.Id && p.UserId == parker)
            .ExecuteUpdateAsync(p => p.SetProperty(x => x.Response, CallResponse.Pending), ct);
        await scoped.SaveChangesAsync(ct);
        await scope.ServiceProvider.GetRequiredService<IParkedCallRinger>().RingAgainAsync(tracked, ct);
    }

    /// <summary>A transfer nobody answered in time rings the one who transferred it again (T-780); answered, it is done.</summary>
    private async Task RingBackAsync(Call call, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (await scope.ServiceProvider.GetRequiredService<JobIdentity>().ActAsAsync(call.TenantId, call.RingBackTo!.Value, ct) != ResolveFailure.None)
        {
            return;
        }

        var scoped = scope.ServiceProvider.GetRequiredService<BlueChatDbContext>();
        var tracked = await scoped.Calls.SingleAsync(c => c.Id == call.Id, ct);
        var target = await scoped.CallParticipants.FirstOrDefaultAsync(p => p.CallId == call.Id && p.UserId == tracked.TransferredTo, ct);
        var back = tracked.RingBackTo!.Value;
        tracked.RingBackTo = null;
        tracked.TransferredTo = null;
        tracked.TransferredAt = null;
        if (target is { Response: CallResponse.Joined })
        {
            await scoped.SaveChangesAsync(ct);
            return;
        }

        if (target is { Response: CallResponse.Pending })
        {
            target.Response = CallResponse.Missed;
        }

        await scoped.CallParticipants.Where(p => p.CallId == call.Id && p.UserId == back)
            .ExecuteUpdateAsync(p => p.SetProperty(x => x.Response, CallResponse.Pending), ct);
        await scoped.SaveChangesAsync(ct);
        await scope.ServiceProvider.GetRequiredService<IParkedCallRinger>().RingAgainAsync(tracked, ct);
    }

    private async Task RecordAttendanceAsync(Call call, DateTimeOffset now, CancellationToken ct)
    {
        var present = await nodes.PeopleAsync(call.Id);
        var presenting = await nodes.ScreensAsync(call.Id);
        var open = await db.CallAttendance.IgnoreQueryFilters().Where(a => a.CallId == call.Id && a.LeftAt == null && a.DeletedAt == null)
            .Select(a => new { a.UserId, a.Presenting }).ToListAsync(ct);
        if (present.SetEquals(open.Select(a => a.UserId)) && open.All(a => a.Presenting == presenting.Contains(a.UserId)))
        {
            return; // nothing changed: no scope, no write
        }

        await using var scope = scopes.CreateAsyncScope();
        if (await scope.ServiceProvider.GetRequiredService<JobIdentity>().ActAsAsync(call.TenantId, call.StartedBy, ct) == ResolveFailure.None)
        {
            await CallAttendanceLog.RecordAsync(scope.ServiceProvider.GetRequiredService<BlueChatDbContext>(), call.Id, present, now, ct,
                scope.ServiceProvider.GetRequiredService<BlueChat.Infrastructure.Presence.PresenceStore>(),
                scope.ServiceProvider.GetRequiredService<IUserEventPublisher>(), call.TenantId, presenting);
        }
    }

    public async Task<int> RunAsync(DateTimeOffset now, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var ringingBefore = now - RingFor;
        var calls = await db.Calls.FromSql($"""
                SELECT * FROM chat.calls WHERE deleted_at IS NULL AND state <> 'Ended'
                ORDER BY created_at LIMIT 200
                """).IgnoreQueryFilters().AsNoTracking().ToListAsync(ct);
        var ended = 0;
        foreach (var call in calls)
        {
            string? how = null;
            // Simultaneous ring after its delay (T-764), acting as the caller.
            if (call.State == CallState.Ringing && call.AlsoRingAt is { } alsoAt && alsoAt <= now)
            {
                await using var ringScope = scopes.CreateAsyncScope();
                if (await ringScope.ServiceProvider.GetRequiredService<JobIdentity>().ActAsAsync(call.TenantId, call.StartedBy, ct) == ResolveFailure.None)
                {
                    await ringScope.ServiceProvider.GetRequiredService<IParkedCallRinger>().RingDelayedAsync(call.Id, ct);
                }

                // Its ring time may have changed with it (T-766): judged at the next sweep.
                continue;
            }

            // A one-on-one call rings as long as the person called set (T-762).
            if (call.State == CallState.Ringing && (call.RingSeconds is { } ring ? call.CreatedAt < now - TimeSpan.FromSeconds(ring) : call.CreatedAt < ringingBefore))
            {
                how = CallEndings.Missed;
            }
            else if (call.State == CallState.Active)
            {
                await RecordAttendanceAsync(call, now, ct);
                if (call.ParkCode is not null && call.ParkedAt < now - ParkedFor)
                {
                    await RingParkerAgainAsync(call, ct);
                }

                if (call.RingBackTo is not null && call.TransferredAt < now - RingFor)
                {
                    await RingBackAsync(call, ct);
                }

                if ((call.AnsweredAt ?? call.CreatedAt) < now - MaxLength)
                {
                    // Everyone on the node is let go, as when the organiser ends it for everyone.
                    await nodes.SendToCallAsync(call.NodeId, new BlueChat.Media.NodeCommand(call.Id, BlueChat.Media.NodeAction.End));
                    how = CallEndings.Ended;
                }
                else if (await nodes.OccupancyAsync(call.Id) > 0)
                {
                    await db.Calls.IgnoreQueryFilters().Where(c => c.Id == call.Id).ExecuteUpdateAsync(c => c.SetProperty(x => x.LastOccupiedAt, now), ct);
                    continue;
                }

                if ((call.LastOccupiedAt ?? call.AnsweredAt ?? call.CreatedAt) < now - EmptyFor)
                {
                    how = CallEndings.Ended;
                }
            }

            if (how is null)
            {
                continue;
            }

            // Each ending runs in its own scope, acting as the caller (the call message and missed-call items are theirs).
            await using var scope = scopes.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<JobIdentity>().ActAsAsync(call.TenantId, call.StartedBy, ct) != ResolveFailure.None)
            {
                continue;
            }

            var endings = scope.ServiceProvider.GetRequiredService<CallEndings>();
            var tracked = await scope.ServiceProvider.GetRequiredService<BlueChatDbContext>().Calls.SingleAsync(c => c.Id == call.Id, ct);
            await endings.EndAsync(tracked, how, now, ct);
            ended++;
        }

        return ended;
    }
}

/// <summary>
/// Attendance (T-176): who the media node reports in a call, compared with the stretches still open — someone new opens one,
/// someone gone closes theirs. Measured at the sweep's pace (5 s), as the call's caller in its tenant. Whether each one is sharing
/// their screen is kept on their open stretch (presence "Presenting", T-101).
/// </summary>
public static class CallAttendanceLog
{
    public static async Task RecordAsync(BlueChatDbContext db, Guid callId, IReadOnlySet<Guid> present, DateTimeOffset now, CancellationToken ct,
        BlueChat.Infrastructure.Presence.PresenceStore? presence = null, IUserEventPublisher? events = null, Guid? tenantId = null,
        IReadOnlySet<Guid>? presenting = null)
    {
        presenting ??= new HashSet<Guid>();
        var open = await db.CallAttendance.Where(a => a.CallId == callId && a.LeftAt == null).ToListAsync(ct);
        foreach (var gone in open.Where(a => !present.Contains(a.UserId)))
        {
            gone.LeftAt = now;
            gone.Presenting = false;
        }

        // Started or stopped sharing their screen while in.
        var switched = open.Where(a => a.LeftAt is null && a.Presenting != presenting.Contains(a.UserId)).ToList();
        foreach (var stretch in switched)
        {
            stretch.Presenting = !stretch.Presenting;
        }

        // Only people of the call's own organisation, and the anonymous guests let into this call (T-176, T-178): the node reports
        // ticket subjects, which the API issued in this tenant.
        var arrived = present.Where(id => open.All(a => a.UserId != id)).ToList();
        var known = await db.Users.Where(u => arrived.Contains(u.Id)).Select(u => u.Id)
            .Union(db.CallParticipants.Where(p => p.CallId == callId && p.GuestName != null && arrived.Contains(p.UserId)).Select(p => p.UserId))
            .ToListAsync(ct);
        foreach (var userId in known)
        {
            db.CallAttendance.Add(new CallAttendance { CallId = callId, UserId = userId, JoinedAt = now, Presenting = presenting.Contains(userId) });
        }

        await db.SaveChangesAsync(ct);
        // In a call / in a meeting changed for these people (T-101): those watching them, and they themselves, look again.
        if (presence is not null && events is not null && tenantId is { } tenant)
        {
            // Someone showing as offline or in Do not disturb by choice: their watchers are not told they came or went (BUG-086).
            var changed = open.Where(a => a.LeftAt is not null).Concat(switched).Select(a => a.UserId).Concat(known).Distinct().ToList();
            var hidden = await db.PresenceSettings.AsNoTracking().Where(p => changed.Contains(p.UserId)
                    && (p.Status == PresenceAvailability.Offline || p.Status == PresenceAvailability.DoNotDisturb) && (p.StatusUntil == null || p.StatusUntil > now))
                .Select(p => p.UserId).ToListAsync(ct);
            foreach (var userId in changed.Except(hidden))
            {
                var payload = JsonSerializer.SerializeToElement(new { userId }, ValkeyUserEventPublisher.Json);
                var recipients = (await presence.WatchersAsync(tenant, userId, now)).Append(userId).Distinct();
                await events.PublishManyAsync(recipients.Select(to => new UserEvent(Guid.CreateVersion7(), tenant, to, "presence.stale", payload, now)).ToList(), ct);
            }
        }
    }
}

public sealed class CallSweepWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<CallSweepWorker> log) : BackgroundService
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval, clock);
        do
        {
            try
            {
                await CallSweep.OnePass.WaitAsync(stoppingToken);
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<CallSweep>().RunAsync(clock.GetUtcNow(), stoppingToken);
                    await scope.ServiceProvider.GetRequiredService<Rewinds>().SweepAsync(clock.GetUtcNow(), stoppingToken);
                }
                finally
                {
                    CallSweep.OnePass.Release();
                }
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "Call sweep failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

/// <summary>Rings again the one who parked a call (T-535): the call's event as for any ringing, sent by the application layer.</summary>
public interface IParkedCallRinger
{
    Task RingAgainAsync(Call call, CancellationToken ct);

    /// <summary>Rings the people a delayed simultaneous ring holds back (T-764).</summary>
    Task RingDelayedAsync(Guid callId, CancellationToken ct);
}
