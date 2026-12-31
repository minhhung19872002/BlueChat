using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Meetings;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

// Meeting rooms (T-511). Microsoft: rooms are reserved "by including the room mailbox in meeting requests", have a "Capacity", are grouped
// "by building", and a room declines a request on "A scheduling conflict with an existing reservation" (learn.microsoft.com Exchange
// "Manage resource mailboxes", read 2026-12-14); Teams shows "whether a meeting room is available before confirming it" (support.microsoft.com
// "What's new in Microsoft Teams", June 2026, read 2026-12-14).

/// <summary><c>Available</c> is set when the list was asked for a time: whether no other meeting books the room then.</summary>
public sealed record BookableRoomDto(Guid Id, string Name, string? Building, int? Capacity, bool? Available = null, int? ReleaseAfterMinutes = null);

/// <summary>The organisation's rooms by building and name; with <c>From</c> and <c>To</c>, whether each is free then (the meeting being
/// edited, <c>MeetingId</c>, does not count against its own room).</summary>
public sealed record GetBookableRooms(DateTimeOffset? From = null, DateTimeOffset? To = null, Guid? MeetingId = null) : IRequest<IReadOnlyList<BookableRoomDto>>;

public sealed record AddBookableRoom(string Name, string? Building, int? Capacity) : IRequest<BookableRoomDto>;

public sealed record DeleteBookableRoom(Guid Id) : IRequest;

/// <summary>Books a room for a meeting, or frees it (<c>RoomId</c> null). Only its organisers; refused while another meeting has the room.</summary>
public sealed record SetMeetingRoom(Guid MeetingId, Guid? RoomId) : IRequest<MeetingDto>;

public static class BookableRoomRules
{
    public const int MaxPerTenant = 1000;
}

public sealed class GetBookableRoomsValidator : AbstractValidator<GetBookableRooms>
{
    public GetBookableRoomsValidator()
    {
        RuleFor(x => x.To).Must((x, to) => (x.From is null) == (to is null) && (to is null || (to > x.From && to - x.From <= TimeSpan.FromDays(WholeDays.Max))))
            .WithErrorCode("meeting_time_invalid");
    }
}

public sealed class AddBookableRoomValidator : AbstractValidator<AddBookableRoom>
{
    public AddBookableRoomValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100).Must(name => name == name?.Trim());
        RuleFor(x => x.Building).MaximumLength(100);
        RuleFor(x => x.Capacity).InclusiveBetween(1, 10_000);
    }
}

public sealed class SetMeetingRoomValidator : AbstractValidator<SetMeetingRoom>
{
    public SetMeetingRoomValidator() => RuleFor(x => x.RoomId).Must(id => id != Guid.Empty);
}

/// <summary>When rooms are taken: a meeting's times, each occurrence of a recurring one (moved or cancelled occurrences as they are now).</summary>
public sealed class RoomBookings(BlueChatDbContext db)
{
    /// <summary>How far ahead a recurring meeting's occurrences are checked against other bookings.</summary>
    public static readonly TimeSpan Horizon = TimeSpan.FromDays(366);

    /// <summary>The rooms among <paramref name="roomIds"/> some other meeting holds at any of <paramref name="windows"/>.</summary>
    public async Task<HashSet<Guid>> TakenAsync(IReadOnlyCollection<Guid> roomIds, IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)> windows,
        Guid? except, CancellationToken ct)
    {
        if (roomIds.Count == 0 || windows.Count == 0)
        {
            return [];
        }

        var from = windows.Min(w => w.Start);
        var to = windows.Max(w => w.End);
        var others = await db.Meetings.AsNoTracking()
            .Where(m => m.RoomId != null && roomIds.Contains(m.RoomId.Value) && m.Id != except && m.CancelledAt == null
                && m.StartAt < to && (m.Recurrence != null || m.EndAt > from))
            .ToListAsync(ct);
        var taken = new HashSet<Guid>();
        foreach (var other in others)
        {
            if ((await HeldAsync(other, other.RoomId!.Value, from, to, ct)).Any(busy => windows.Any(w => busy.Start < w.End && w.Start < busy.End)))
            {
                taken.Add(other.RoomId!.Value);
            }
        }

        return taken;
    }

    /// <summary>The times <paramref name="meeting"/> has the room in [from, to): not those it was released at (T-1049).</summary>
    public async Task<IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)>> HeldAsync(Meeting meeting, Guid roomId, DateTimeOffset from, DateTimeOffset to,
        CancellationToken ct)
    {
        var times = await TimesAsync(meeting, from, to, ct);
        if (times.Count == 0)
        {
            return times;
        }

        var first = times.Min(t => t.Start);
        var released = await db.RoomCheckIns.AsNoTracking().Where(c => c.MeetingId == meeting.Id && c.RoomId == roomId && c.State == RoomCheckInState.Released
            && c.StartAt >= first && c.StartAt < to).Select(c => c.StartAt).ToListAsync(ct);
        return released.Count == 0 ? times : [.. times.Where(t => !released.Contains(t.Start))];
    }

    /// <summary>A room booked while the meeting is on needs no check-in (T-1049: "if the room was invited after the meeting start time").</summary>
    public async Task ClaimCurrentAsync(Meeting meeting, Guid roomId, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var (start, _) in (await TimesAsync(meeting, now, now.AddTicks(1), ct)).Where(t => t.Start <= now))
        {
            var row = await db.RoomCheckIns.FirstOrDefaultAsync(c => c.MeetingId == meeting.Id && c.RoomId == roomId && c.StartAt == start, ct);
            if (row is null)
            {
                db.RoomCheckIns.Add(row = new RoomCheckIn { MeetingId = meeting.Id, RoomId = roomId, StartAt = start });
            }

            row.State = RoomCheckInState.CheckedIn;
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>The times <paramref name="meeting"/> takes place in [from, to).</summary>
    public async Task<IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)>> TimesAsync(Meeting meeting, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        if (meeting.Recurrence is null)
        {
            return meeting.StartAt < to && meeting.EndAt > from ? [(meeting.StartAt, meeting.EndAt)] : [];
        }

        var changed = await db.MeetingOccurrences.AsNoTracking().Where(o => o.MeetingId == meeting.Id).ToDictionaryAsync(o => o.OriginalStart, ct);
        var times = new List<(DateTimeOffset, DateTimeOffset)>();
        foreach (var start in Recurrence.Occurrences(meeting.StartAt, meeting.TimeZone, meeting.Recurrence, from - Recurrence.Reach(meeting), to))
        {
            if (changed.TryGetValue(start, out var occurrence))
            {
                if (!occurrence.Cancelled)
                {
                    times.Add((occurrence.StartAt, occurrence.EndAt));
                }
            }
            else
            {
                times.Add((start, Recurrence.EndOf(meeting, start)));
            }
        }

        return [.. times.Where(t => t.Item1 < to && t.Item2 > from)];
    }
}

public sealed class GetBookableRoomsHandler(BlueChatDbContext db, RoomBookings bookings) : IRequestHandler<GetBookableRooms, IReadOnlyList<BookableRoomDto>>
{
    public async Task<IReadOnlyList<BookableRoomDto>> Handle(GetBookableRooms request, CancellationToken ct)
    {
        var rooms = await db.BookableRooms.AsNoTracking().OrderBy(r => r.Building).ThenBy(r => r.Name).ToListAsync(ct);
        if (request.From is not { } from || request.To is not { } to)
        {
            return [.. rooms.Select(r => new BookableRoomDto(r.Id, r.Name, r.Building, r.Capacity, ReleaseAfterMinutes: r.ReleaseAfterMinutes))];
        }

        var taken = await bookings.TakenAsync([.. rooms.Select(r => r.Id)], [(from, to)], request.MeetingId, ct);
        return [.. rooms.Select(r => new BookableRoomDto(r.Id, r.Name, r.Building, r.Capacity, !taken.Contains(r.Id), r.ReleaseAfterMinutes))];
    }
}

public sealed class AddBookableRoomHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<AddBookableRoom, BookableRoomDto>
{
    public async Task<BookableRoomDto> Handle(AddBookableRoom request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One tenant's additions run one at a time, so the limit and the unique name hold.
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.TenantId, "bookable-room", ct);
        if (await db.BookableRooms.CountAsync(ct) >= BookableRoomRules.MaxPerTenant)
        {
            throw AppException.BadRequest("rooms_full");
        }

        if (await db.BookableRooms.AnyAsync(r => r.Name == request.Name, ct))
        {
            throw AppException.Conflict("room_name_taken");
        }

        var building = string.IsNullOrWhiteSpace(request.Building) ? null : request.Building.Trim();
        var room = new BookableRoom { Name = request.Name, Building = building, Capacity = request.Capacity };
        db.BookableRooms.Add(room);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new BookableRoomDto(room.Id, room.Name, room.Building, room.Capacity);
    }
}

public sealed class DeleteBookableRoomHandler(BlueChatDbContext db, TimeProvider clock) : IRequestHandler<DeleteBookableRoom>
{
    public async Task Handle(DeleteBookableRoom request, CancellationToken ct)
    {
        var room = await db.BookableRooms.FirstOrDefaultAsync(r => r.Id == request.Id, ct) ?? throw AppException.NotFound("room_not_found");
        // Meetings that booked it keep the reference; they show no room any more.
        room.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }
}

public sealed class SetMeetingRoomHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, RoomBookings bookings, TimeProvider clock)
    : IRequestHandler<SetMeetingRoom, MeetingDto>
{
    public async Task<MeetingDto> Handle(SetMeetingRoom request, CancellationToken ct)
    {
        var meeting = await access.RequireOrganizerAsync(request.MeetingId, ct);
        if (meeting.CancelledAt is not null)
        {
            throw AppException.Conflict("meeting_cancelled");
        }

        if (request.RoomId is { } roomId)
        {
            if (!await db.BookableRooms.AnyAsync(r => r.Id == roomId, ct))
            {
                throw AppException.NotFound("room_not_found");
            }

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // Bookings of one room are decided one at a time, so two meetings cannot take it together.
            await UserLock.AcquireAsync(db, currentUser.TenantId, roomId, "room-booking", ct);
            await bookings.ClaimCurrentAsync(meeting, roomId, clock.GetUtcNow(), ct);
            await RoomCheck.FreeAsync(bookings, meeting, roomId, clock.GetUtcNow(), ct);
            meeting.RoomId = roomId;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        else
        {
            meeting.RoomId = null;
            await db.SaveChangesAsync(ct);
        }

        return await access.DtoAsync(meeting, ct);
    }
}

public static class RoomCheck
{
    /// <summary>Refuses <c>meeting_room_busy</c> when another meeting holds <paramref name="roomId"/> at any time <paramref name="meeting"/>
    /// takes place (a recurring one: its occurrences within <see cref="RoomBookings.Horizon"/> from now, or from its start if later).</summary>
    public static async Task FreeAsync(RoomBookings bookings, Meeting meeting, Guid roomId, DateTimeOffset now, CancellationToken ct)
    {
        var from = meeting.Recurrence is null ? meeting.StartAt : meeting.StartAt > now ? meeting.StartAt : now;
        var times = await bookings.HeldAsync(meeting, roomId, from, from + RoomBookings.Horizon + (meeting.EndAt - meeting.StartAt), ct);
        if ((await bookings.TakenAsync([roomId], times, meeting.Id, ct)).Count > 0)
        {
            throw AppException.Conflict("meeting_room_busy");
        }
    }
}
