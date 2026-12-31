using BlueChat.Application.Features.People;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

// Desks people reserve (T-1047; Microsoft Support "First things to know about bookable desks in Microsoft Teams", read 2026-12-31: calendar, "New"
// > "Desk", the day and time, the building and floor, a suggested desk and "Reserve", or a desk or pool by name; cancelled and changed from the
// calendar). Kinds as in Microsoft Learn "Configure desk booking" (updated 2026-08-05): "Building > Floor > Section > Desk"; a pool of several
// seats is taken up to "its configured capacity"; modes Reservable, Drop-in ("can't be reserved in advance"), Assigned ("permanently linked to a
// specific user and can't be booked by others") and Unavailable.

/// <summary>One desk or pool. <c>Free</c>: with a time asked for, how many of its seats nobody reserved then.</summary>
public sealed record DeskDto(Guid Id, string Name, string? Building, string? Floor, string? Section, string? Features, DeskMode Mode,
    Guid? AssignedTo, string? AssignedName, int Seats, int? Free);

public sealed record DeskReservationDto(Guid Id, Guid DeskId, string DeskName, string? Building, string? Floor, string? Section, DateTimeOffset StartAt, DateTimeOffset EndAt);

public sealed record DeskInput(string Name, string? Building, string? Floor, string? Section, string? Features, DeskMode Mode, Guid? AssignedTo, int Seats);

/// <summary>The organisation's desks by place and name; with <c>From</c> and <c>To</c>, how many seats of each are free then (my reservation being
/// changed, <c>ReservationId</c>, does not count).</summary>
public sealed record GetDesks(DateTimeOffset? From = null, DateTimeOffset? To = null, Guid? ReservationId = null) : IRequest<IReadOnlyList<DeskDto>>;

public sealed record AddDesk(DeskInput Desk) : IRequest<DeskDto>;

public sealed record UpdateDesk(Guid Id, DeskInput Desk) : IRequest<DeskDto>;

/// <summary>Takes the desk away with its reservations that are not over.</summary>
public sealed record DeleteDesk(Guid Id) : IRequest;

/// <summary>My reservations that overlap [From, To).</summary>
public sealed record GetMyDeskReservations(DateTimeOffset From, DateTimeOffset To) : IRequest<IReadOnlyList<DeskReservationDto>>;

public sealed record ReserveDesk(Guid DeskId, DateTimeOffset StartAt, DateTimeOffset EndAt) : IRequest<DeskReservationDto>;

/// <summary>Another time, or another desk, for a reservation of mine.</summary>
public sealed record ChangeDeskReservation(Guid Id, Guid DeskId, DateTimeOffset StartAt, DateTimeOffset EndAt) : IRequest<DeskReservationDto>;

public sealed record CancelDeskReservation(Guid Id) : IRequest;

public static class DeskRules
{
    public const int MaxPerTenant = 5000;
    public const int MaxSeats = 1000;

    /// <summary>As Exchange resource mailboxes start: a reservation lasts at most 24 hours and begins at most 180 days ahead.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromHours(24);
    public static readonly TimeSpan Ahead = TimeSpan.FromDays(180);

    public static bool IsWindow(DateTimeOffset from, DateTimeOffset to, TimeSpan longest) => to > from && to - from <= longest;

    /// <summary>The most seats taken together at any moment of [from, to).</summary>
    public static int Peak(IEnumerable<(DateTimeOffset Start, DateTimeOffset End)> reservations, DateTimeOffset from, DateTimeOffset to)
    {
        var inside = reservations.Where(r => r.Start < to && r.End > from).ToList();
        // The number taken only grows where one starts.
        return inside.Count == 0 ? 0 : inside.Max(at => inside.Count(r => r.Start <= at.Start && r.End > at.Start));
    }
}

public sealed class DeskInputValidator : AbstractValidator<DeskInput>
{
    public DeskInputValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100).Must(name => name == name?.Trim());
        RuleFor(x => x.Building).MaximumLength(100);
        RuleFor(x => x.Floor).MaximumLength(100);
        RuleFor(x => x.Section).MaximumLength(100);
        RuleFor(x => x.Features).MaximumLength(300);
        RuleFor(x => x.Mode).IsInEnum();
        RuleFor(x => x.Seats).InclusiveBetween(1, DeskRules.MaxSeats);
        // An assigned desk is one person's; the other kinds are nobody's.
        RuleFor(x => x).Must(x => (x.Mode == DeskMode.Assigned) == (x.AssignedTo is not null) && (x.Mode != DeskMode.Assigned || x.Seats == 1))
            .WithErrorCode("desk_assignment_invalid");
    }
}

public sealed class AddDeskValidator : AbstractValidator<AddDesk>
{
    public AddDeskValidator() => RuleFor(x => x.Desk).NotNull().SetValidator(new DeskInputValidator());
}

public sealed class UpdateDeskValidator : AbstractValidator<UpdateDesk>
{
    public UpdateDeskValidator() => RuleFor(x => x.Desk).NotNull().SetValidator(new DeskInputValidator());
}

public sealed class GetDesksValidator : AbstractValidator<GetDesks>
{
    public GetDesksValidator() => RuleFor(x => x)
        .Must(x => (x.From is null) == (x.To is null) && (x.From is not { } from || DeskRules.IsWindow(from, x.To!.Value, DeskRules.Longest)))
        .WithErrorCode("desk_time_invalid");
}

public sealed class GetMyDeskReservationsValidator : AbstractValidator<GetMyDeskReservations>
{
    public GetMyDeskReservationsValidator() => RuleFor(x => x).Must(x => DeskRules.IsWindow(x.From, x.To, TimeSpan.FromDays(366))).WithErrorCode("desk_time_invalid");
}

public sealed class ReserveDeskValidator : AbstractValidator<ReserveDesk>
{
    public ReserveDeskValidator(TimeProvider clock) => RuleFor(x => x)
        .Must(x => DeskRules.IsWindow(x.StartAt, x.EndAt, DeskRules.Longest) && x.EndAt > clock.GetUtcNow() && x.StartAt <= clock.GetUtcNow() + DeskRules.Ahead)
        .WithErrorCode("desk_time_invalid");
}

public sealed class ChangeDeskReservationValidator : AbstractValidator<ChangeDeskReservation>
{
    public ChangeDeskReservationValidator(TimeProvider clock) => RuleFor(x => x)
        .Must(x => DeskRules.IsWindow(x.StartAt, x.EndAt, DeskRules.Longest) && x.EndAt > clock.GetUtcNow() && x.StartAt <= clock.GetUtcNow() + DeskRules.Ahead)
        .WithErrorCode("desk_time_invalid");
}

public sealed class DeskList(BlueChatDbContext db)
{
    public async Task<IReadOnlyList<DeskDto>> DtosAsync(IReadOnlyList<Desk> desks, Dictionary<Guid, int>? free, CancellationToken ct)
    {
        var people = desks.Where(d => d.AssignedTo is not null).Select(d => d.AssignedTo!.Value).Distinct().ToList();
        var names = people.Count == 0 ? [] : await db.Users.AsNoTracking().Where(u => people.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        return [.. desks.Select(d => new DeskDto(d.Id, d.Name, d.Building, d.Floor, d.Section, d.Features, d.Mode, d.AssignedTo,
            d.AssignedTo is { } person ? names.GetValueOrDefault(person) : null, d.Seats, free?.GetValueOrDefault(d.Id, d.Seats)))];
    }

    public static DeskReservationDto Dto(DeskReservation reservation, Desk desk) =>
        new(reservation.Id, desk.Id, desk.Name, desk.Building, desk.Floor, desk.Section, reservation.StartAt, reservation.EndAt);

    /// <summary>Refuses a desk that cannot be reserved, one that is full then, and a second seat for me at the same time in the same pool.</summary>
    public async Task<Desk> FreeAsync(Guid deskId, DateTimeOffset from, DateTimeOffset to, Guid me, Guid? except, CancellationToken ct)
    {
        var desk = await db.Desks.AsNoTracking().FirstOrDefaultAsync(d => d.Id == deskId, ct) ?? throw AppException.NotFound("desk_not_found");
        if (desk.Mode != DeskMode.Reservable)
        {
            throw AppException.Conflict("desk_not_reservable");
        }

        var taken = await db.DeskReservations.AsNoTracking().Where(r => r.DeskId == deskId && r.Id != except && r.StartAt < to && r.EndAt > from).ToListAsync(ct);
        if (taken.Any(r => r.UserId == me))
        {
            throw AppException.Conflict("desk_already_mine");
        }

        return DeskRules.Peak(taken.Select(r => (r.StartAt, r.EndAt)), from, to) < desk.Seats ? desk : throw AppException.Conflict("desk_taken");
    }
}

public sealed class GetDesksHandler(BlueChatDbContext db, DeskList list, ICurrentUser currentUser) : IRequestHandler<GetDesks, IReadOnlyList<DeskDto>>
{
    public async Task<IReadOnlyList<DeskDto>> Handle(GetDesks request, CancellationToken ct)
    {
        await GuestRules.RequireMemberAsync(db, currentUser, ct);
        var desks = await db.Desks.AsNoTracking().OrderBy(d => d.Building).ThenBy(d => d.Floor).ThenBy(d => d.Section).ThenBy(d => d.Name).ToListAsync(ct);
        if (request.From is not { } from || request.To is not { } to)
        {
            return await list.DtosAsync(desks, null, ct);
        }

        var me = currentUser.UserId;
        var taken = (await db.DeskReservations.AsNoTracking()
                .Where(r => r.StartAt < to && r.EndAt > from && !(r.Id == request.ReservationId && r.UserId == me)).ToListAsync(ct))
            .GroupBy(r => r.DeskId).ToDictionary(g => g.Key, g => DeskRules.Peak(g.Select(r => (r.StartAt, r.EndAt)), from, to));
        return await list.DtosAsync(desks, desks.ToDictionary(d => d.Id, d => Math.Max(0, d.Seats - taken.GetValueOrDefault(d.Id))), ct);
    }
}

public sealed class SaveDeskHandler(BlueChatDbContext db, DeskList list, ICurrentUser currentUser, TimeProvider clock)
    : IRequestHandler<AddDesk, DeskDto>, IRequestHandler<UpdateDesk, DeskDto>, IRequestHandler<DeleteDesk>
{
    public async Task<DeskDto> Handle(AddDesk request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One tenant's additions run one at a time, so the limit and the unique name hold.
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.TenantId, "desk", ct);
        if (await db.Desks.CountAsync(ct) >= DeskRules.MaxPerTenant)
        {
            throw AppException.BadRequest("desks_full");
        }

        var desk = new Desk { Name = request.Desk.Name };
        await FillAsync(desk, request.Desk, ct);
        db.Desks.Add(desk);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (await list.DtosAsync([desk], null, ct))[0];
    }

    public async Task<DeskDto> Handle(UpdateDesk request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.TenantId, "desk", ct);
        var desk = await db.Desks.FirstOrDefaultAsync(d => d.Id == request.Id, ct) ?? throw AppException.NotFound("desk_not_found");
        await FillAsync(desk, request.Desk, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (await list.DtosAsync([desk], null, ct))[0];
    }

    public async Task Handle(DeleteDesk request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Not while someone is reserving it.
        await UserLock.AcquireAsync(db, currentUser.TenantId, request.Id, "desk-reservation", ct);
        var desk = await db.Desks.FirstOrDefaultAsync(d => d.Id == request.Id, ct) ?? throw AppException.NotFound("desk_not_found");
        var now = clock.GetUtcNow();
        desk.DeletedAt = now;
        await db.DeskReservations.Where(r => r.DeskId == desk.Id && r.EndAt > now).ExecuteUpdateAsync(set => set.SetProperty(r => r.DeletedAt, now), ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private async Task FillAsync(Desk desk, DeskInput input, CancellationToken ct)
    {
        static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        var (building, floor) = (Text(input.Building), Text(input.Floor));
        // Desks are numbered anew on every floor: the name is one of its floor.
        if (await db.Desks.AnyAsync(d => d.Id != desk.Id && d.Name == input.Name && d.Building == building && d.Floor == floor, ct))
        {
            throw AppException.Conflict("desk_name_taken");
        }

        if (input.AssignedTo is { } person && !await db.Users.AnyAsync(u => u.Id == person && u.Status == UserStatus.Active, ct))
        {
            throw AppException.NotFound("user_not_found");
        }

        (desk.Name, desk.Building, desk.Floor, desk.Section, desk.Features) = (input.Name, building, floor, Text(input.Section), Text(input.Features));
        (desk.Mode, desk.AssignedTo, desk.Seats) = (input.Mode, input.AssignedTo, input.Seats);
    }
}

public sealed class DeskReservationsHandler(BlueChatDbContext db, DeskList list, ICurrentUser currentUser, TimeProvider clock)
    : IRequestHandler<GetMyDeskReservations, IReadOnlyList<DeskReservationDto>>, IRequestHandler<ReserveDesk, DeskReservationDto>,
        IRequestHandler<ChangeDeskReservation, DeskReservationDto>, IRequestHandler<CancelDeskReservation>
{
    public async Task<IReadOnlyList<DeskReservationDto>> Handle(GetMyDeskReservations request, CancellationToken ct)
    {
        var me = currentUser.UserId;
        var found = await (from r in db.DeskReservations.AsNoTracking()
                           join d in db.Desks.AsNoTracking() on r.DeskId equals d.Id
                           where r.UserId == me && r.StartAt < request.To && r.EndAt > request.From
                           orderby r.StartAt
                           select new { r, d }).ToListAsync(ct);
        return [.. found.Select(f => DeskList.Dto(f.r, f.d))];
    }

    public async Task<DeskReservationDto> Handle(ReserveDesk request, CancellationToken ct)
    {
        await GuestRules.RequireMemberAsync(db, currentUser, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One desk's reservations are decided one at a time, so two people cannot take its last seat together.
        await UserLock.AcquireAsync(db, currentUser.TenantId, request.DeskId, "desk-reservation", ct);
        var desk = await list.FreeAsync(request.DeskId, request.StartAt, request.EndAt, currentUser.UserId, null, ct);
        var reservation = new DeskReservation { DeskId = desk.Id, UserId = currentUser.UserId, StartAt = request.StartAt.ToUniversalTime(), EndAt = request.EndAt.ToUniversalTime() };
        db.DeskReservations.Add(reservation);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return DeskList.Dto(reservation, desk);
    }

    public async Task<DeskReservationDto> Handle(ChangeDeskReservation request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, request.DeskId, "desk-reservation", ct);
        var reservation = await MineAsync(request.Id, ct);
        var desk = await list.FreeAsync(request.DeskId, request.StartAt, request.EndAt, currentUser.UserId, reservation.Id, ct);
        (reservation.DeskId, reservation.StartAt, reservation.EndAt) = (desk.Id, request.StartAt.ToUniversalTime(), request.EndAt.ToUniversalTime());
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return DeskList.Dto(reservation, desk);
    }

    public async Task Handle(CancelDeskReservation request, CancellationToken ct)
    {
        (await MineAsync(request.Id, ct)).DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }

    private async Task<DeskReservation> MineAsync(Guid id, CancellationToken ct)
    {
        var me = currentUser.UserId;
        return await db.DeskReservations.FirstOrDefaultAsync(r => r.Id == id && r.UserId == me, ct) ?? throw AppException.NotFound("desk_reservation_not_found");
    }
}
