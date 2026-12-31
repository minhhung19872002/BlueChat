using System.Globalization;
using BlueChat.Domain;
using BlueChat.Infrastructure.Activity;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Tenancy;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Application.Features.Meetings;

// Checking in to a booked room (T-1049). Microsoft Learn "Enable check-in and auto-release" (updated 2026-08-25, read 2026-12-31): "If no one
// checks in within a configurable time window, the space releases automatically and becomes available for others to book"; "The default policy
// is 10 minutes"; "Meeting organizer and attendees can check in through the Teams meeting chat", where "a confirmation appears" or
// "participants see a message that the room is released". "Check-in and room release" (updated 2026-06-16): off by default, the button
// "appears ~20 minutes before the meeting start time", the organiser is told, and a room invited after the start is checked in by itself.

/// <summary>How long after a meeting's start its room waits for someone to check in (minutes); null: it is never released.</summary>
public sealed record SetRoomRelease(Guid RoomId, int? AfterMinutes) : IRequest<BookableRoomDto>;

/// <summary>Someone of the meeting is in its room: for the time it takes place at <paramref name="StartAt"/>.</summary>
public sealed record CheckInToRoom(Guid MeetingId, DateTimeOffset StartAt) : IRequest<MeetingDto>;

public static class RoomCheckInRules
{
    public const int DefaultMinutes = 10;
    public const int MinMinutes = 5;
    public const int MaxMinutes = 60;

    /// <summary>How long before the start people can check in.</summary>
    public static readonly TimeSpan Opens = TimeSpan.FromMinutes(20);

    /// <summary>How long before the start the meeting chat asks for it.</summary>
    public static readonly TimeSpan Asks = TimeSpan.FromMinutes(10);

    /// <summary>When a room asked for at <paramref name="askedAt"/> is released: never within five minutes of asking, however late that was.</summary>
    public static DateTimeOffset ReleaseAt(DateTimeOffset start, int minutes, DateTimeOffset askedAt)
    {
        var (due, soonest) = (start.AddMinutes(minutes), askedAt.AddMinutes(MinMinutes));
        return due > soonest ? due : soonest;
    }

    public const string AskEvent = "room.checkIn";
    public const string DoneEvent = "room.checkedIn";
    public const string ReleasedEvent = "room.released";

    /// <summary>What the chat's line is about, for the button in it: meeting, start, when the room is released and its name. No person is named:
    /// a meeting may hide its attendees' names.</summary>
    public static SystemEvent Event(string type, Meeting meeting, DateTimeOffset start, DateTimeOffset releaseAt, string room) => new(type, meeting.OrganizerId, [],
        string.Join('|', meeting.Id, Time(start), Time(releaseAt), room));

    private static string Time(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}

public sealed class SetRoomReleaseValidator : AbstractValidator<SetRoomRelease>
{
    public SetRoomReleaseValidator() => RuleFor(x => x.AfterMinutes).InclusiveBetween(RoomCheckInRules.MinMinutes, RoomCheckInRules.MaxMinutes);
}

public sealed class SetRoomReleaseHandler(BlueChatDbContext db) : IRequestHandler<SetRoomRelease, BookableRoomDto>
{
    public async Task<BookableRoomDto> Handle(SetRoomRelease request, CancellationToken ct)
    {
        var room = await db.BookableRooms.FirstOrDefaultAsync(r => r.Id == request.RoomId, ct) ?? throw AppException.NotFound("room_not_found");
        room.ReleaseAfterMinutes = request.AfterMinutes;
        await db.SaveChangesAsync(ct);
        return new BookableRoomDto(room.Id, room.Name, room.Building, room.Capacity, ReleaseAfterMinutes: room.ReleaseAfterMinutes);
    }
}

public sealed class CheckInToRoomHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, RoomBookings bookings, IMessageStore store, TimeProvider clock)
    : IRequestHandler<CheckInToRoom, MeetingDto>
{
    public async Task<MeetingDto> Handle(CheckInToRoom request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        var start = request.StartAt.ToUniversalTime();
        if (meeting.CancelledAt is not null)
        {
            throw AppException.Conflict("meeting_cancelled");
        }

        var room = meeting.RoomId is { } roomId ? await db.BookableRooms.AsNoTracking().FirstOrDefaultAsync(r => r.Id == roomId, ct) : null;
        if (room is null)
        {
            // Released from a single meeting, which then has none.
            throw await db.RoomCheckIns.AnyAsync(c => c.MeetingId == meeting.Id && c.StartAt == start && c.State == RoomCheckInState.Released, ct)
                ? AppException.Conflict("room_released") : AppException.NotFound("room_not_found");
        }

        var now = clock.GetUtcNow();
        var time = (await bookings.TimesAsync(meeting, start, start.AddTicks(1), ct)).FirstOrDefault(t => t.Start == start);
        if (room.ReleaseAfterMinutes is not { } minutes || time == default || now < start - RoomCheckInRules.Opens || now >= time.End)
        {
            throw AppException.Conflict("room_check_in_closed");
        }

        var existing = await db.RoomCheckIns.AsNoTracking().FirstOrDefaultAsync(c => c.MeetingId == meeting.Id && c.RoomId == room.Id && c.StartAt == start, ct);
        if (existing?.State != RoomCheckInState.CheckedIn)
        {
            await store.StoreSystemAsync(meeting.ConversationId, RoomCheckInRules.Event(RoomCheckInRules.DoneEvent, meeting, start, start.AddMinutes(minutes), room.Name),
                async _ =>
                {
                    // The room is given to someone else or kept, not both.
                    await UserLock.AcquireAsync(db, currentUser.TenantId, room.Id, "room-booking", ct);
                    var row = await db.RoomCheckIns.FirstOrDefaultAsync(c => c.MeetingId == meeting.Id && c.RoomId == room.Id && c.StartAt == start, ct);
                    if (row?.State == RoomCheckInState.Released)
                    {
                        throw AppException.Conflict("room_released");
                    }

                    if (row is null)
                    {
                        db.RoomCheckIns.Add(row = new RoomCheckIn { MeetingId = meeting.Id, RoomId = room.Id, StartAt = start });
                    }

                    (row.State, row.UserId) = (RoomCheckInState.CheckedIn, currentUser.UserId);
                    await db.SaveChangesAsync(ct);
                }, ct);
        }

        var dto = await access.DtoAsync(meeting, ct);
        return meeting.Recurrence is null ? dto : (await access.WithRoomCheckInsAsync([dto with { StartAt = time.Start, EndAt = time.End, OccurrenceStart = start }], ct))[0];
    }
}

/// <summary>Asks in the meeting chat for someone to check in, and releases the rooms where nobody did.</summary>
public sealed class RoomReleases(BlueChatDbContext db, ITenantContext tenant, RoomBookings bookings, IServiceScopeFactory scopes, ILogger<RoomReleases> log)
{
    /// <summary>How many rooms were asked for or released.</summary>
    public async Task<int> RunAsync(DateTimeOffset now, CancellationToken ct)
    {
        var tenants = await db.BookableRooms.IgnoreQueryFilters().AsNoTracking().Where(r => r.DeletedAt == null && r.ReleaseAfterMinutes != null)
            .Select(r => r.TenantId).Distinct().ToListAsync(ct);
        var done = 0;
        foreach (var tenantId in tenants)
        {
            await using var scope = scopes.CreateAsyncScope();
            done += await scope.ServiceProvider.GetRequiredService<RoomReleases>().TenantAsync(tenantId, now, ct);
        }

        return done;
    }

    private async Task<int> TenantAsync(Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        tenant.Set(tenantId, null);
        // Meetings that began longer ago than a room can wait are left as they are.
        var (from, to) = (now.AddMinutes(-RoomCheckInRules.MaxMinutes - RoomCheckInRules.MinMinutes), now + RoomCheckInRules.Asks);
        var rooms = await db.BookableRooms.AsNoTracking().Where(r => r.ReleaseAfterMinutes != null).ToDictionaryAsync(r => r.Id, ct);
        var ids = rooms.Keys.ToList();
        var meetings = await db.Meetings.AsNoTracking().Where(m => m.RoomId != null && ids.Contains(m.RoomId.Value) && m.CancelledAt == null
            && m.StartAt <= to && (m.Recurrence != null || m.EndAt > now)).ToListAsync(ct);
        var meetingIds = meetings.Select(m => m.Id).ToList();
        var known = (await db.RoomCheckIns.AsNoTracking().Where(c => meetingIds.Contains(c.MeetingId) && c.StartAt >= from).ToListAsync(ct))
            .ToDictionary(c => (c.MeetingId, c.RoomId, c.StartAt));
        var done = 0;
        foreach (var meeting in meetings)
        {
            var room = rooms[meeting.RoomId!.Value];
            foreach (var (start, _) in (await bookings.TimesAsync(meeting, now, to.AddTicks(1), ct)).Where(t => t.Start >= from && t.Start <= to))
            {
                var row = known.GetValueOrDefault((meeting.Id, room.Id, start));
                var ask = row is null && now < start.AddMinutes(room.ReleaseAfterMinutes!.Value);
                if (!ask && !(row?.State == RoomCheckInState.Asked && now >= RoomCheckInRules.ReleaseAt(start, room.ReleaseAfterMinutes!.Value, row.CreatedAt)))
                {
                    continue;
                }

                try
                {
                    // Each in its own unit of work, as the meeting's organiser.
                    await using var scope = scopes.CreateAsyncScope();
                    if (await scope.ServiceProvider.GetRequiredService<RoomReleaseStep>().RunAsync(tenantId, meeting.Id, room.Id, start, ask, now, ct))
                    {
                        done++;
                    }
                }
                catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    log.LogError(error, "Room check-in of meeting {MeetingId} failed", meeting.Id);
                }
            }
        }

        return done;
    }
}

/// <summary>One step for one meeting's room: asking for check-in, or releasing it.</summary>
public sealed class RoomReleaseStep(BlueChatDbContext db, JobIdentity identity, IMessageStore store, ActivityFeed activity)
{
    private sealed class NotNeeded : Exception;

    public async Task<bool> RunAsync(Guid tenantId, Guid meetingId, Guid roomId, DateTimeOffset start, bool ask, DateTimeOffset now, CancellationToken ct)
    {
        var organizer = await db.Meetings.IgnoreQueryFilters().AsNoTracking().Where(m => m.Id == meetingId && m.TenantId == tenantId).Select(m => m.OrganizerId).FirstAsync(ct);
        if (await identity.ActAsAsync(tenantId, organizer, ct) != ResolveFailure.None)
        {
            return false;
        }

        var meeting = await db.Meetings.FirstAsync(m => m.Id == meetingId, ct);
        var room = await db.BookableRooms.AsNoTracking().FirstAsync(r => r.Id == roomId, ct);
        var releaseAt = RoomCheckInRules.ReleaseAt(start, room.ReleaseAfterMinutes ?? RoomCheckInRules.DefaultMinutes, now);
        try
        {
            await store.StoreSystemAsync(meeting.ConversationId,
                RoomCheckInRules.Event(ask ? RoomCheckInRules.AskEvent : RoomCheckInRules.ReleasedEvent, meeting, start, ask ? releaseAt : now, room.Name),
                async _ =>
                {
                    await UserLock.AcquireAsync(db, tenantId, roomId, "room-booking", ct);
                    var row = await db.RoomCheckIns.FirstOrDefaultAsync(c => c.MeetingId == meetingId && c.RoomId == roomId && c.StartAt == start, ct);
                    // Someone checked in, or another server did this, meanwhile; or the meeting has another room by now.
                    if ((ask ? row is not null : row?.State != RoomCheckInState.Asked)
                        || await db.Meetings.AsNoTracking().Where(m => m.Id == meetingId).Select(m => m.RoomId).FirstAsync(ct) != roomId)
                    {
                        throw new NotNeeded();
                    }

                    if (row is null)
                    {
                        db.RoomCheckIns.Add(new RoomCheckIn { MeetingId = meetingId, RoomId = roomId, StartAt = start });
                    }
                    else
                    {
                        row.State = RoomCheckInState.Released;
                        // A series keeps its room for its other times.
                        meeting.RoomId = meeting.Recurrence is null ? null : meeting.RoomId;
                        await activity.PrepareCalendarAsync([organizer], "updates", ct);
                        activity.RoomReleased(organizer, meeting.ConversationId, $"{room.Name} · {meeting.Title}");
                    }

                    await db.SaveChangesAsync(ct);
                }, ct);
        }
        catch (NotNeeded)
        {
            return false;
        }

        if (!ask)
        {
            await activity.PublishAsync(ct);
        }

        return true;
    }
}

public sealed class RoomReleaseWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<RoomReleaseWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<RoomReleases>().RunAsync(clock.GetUtcNow(), stoppingToken);
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "Room release pass failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
