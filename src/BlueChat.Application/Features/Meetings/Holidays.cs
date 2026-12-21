using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// The organisation's holidays (T-857; Microsoft Support "Get started with the Microsoft Teams calendar", read 2026-12-21: "View multiple
/// calendars at the same time": other people's calendars, "and calendars that highlight birthdays or holidays"). Microsoft does not say
/// where the holidays come from; in BlueChat admins who edit policies keep the organisation's list (a day off on a date, or on the same
/// day every year), and everyone may show it as a "Holidays" calendar beside their own. The limits are BlueChat's own.
/// </summary>
public static class HolidayRules
{
    public const int MaxPerTenant = 200;
    public const int MaxNameLength = 100;
}

public sealed record HolidayDto(Guid Id, string Name, DateOnly Date, bool Yearly);

public sealed record GetHolidays : IRequest<IReadOnlyList<HolidayDto>>;

public sealed record AddHoliday(string Name, DateOnly Date, bool Yearly) : IRequest<HolidayDto>;

public sealed record DeleteHoliday(Guid Id) : IRequest;

public sealed class AddHolidayValidator : AbstractValidator<AddHoliday>
{
    public AddHolidayValidator()
    {
        RuleFor(request => request.Name).Must(name => !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= HolidayRules.MaxNameLength);
        RuleFor(request => request.Date).Must(date => date.Year is >= 1900 and <= 2200);
    }
}

public sealed class GetHolidaysHandler(BlueChatDbContext db) : IRequestHandler<GetHolidays, IReadOnlyList<HolidayDto>>
{
    public async Task<IReadOnlyList<HolidayDto>> Handle(GetHolidays request, CancellationToken ct) =>
        await db.Holidays.AsNoTracking().OrderBy(item => item.Date).ThenBy(item => item.Name)
            .Select(item => new HolidayDto(item.Id, item.Name, item.Date, item.Yearly)).ToListAsync(ct);
}

public sealed class AddHolidayHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<AddHoliday, HolidayDto>
{
    public async Task<HolidayDto> Handle(AddHoliday request, CancellationToken ct)
    {
        var name = request.Name.Trim();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One tenant's additions run one at a time, so the limit and the unique day and name hold.
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.TenantId, "holiday", ct);
        if (await db.Holidays.CountAsync(ct) >= HolidayRules.MaxPerTenant)
        {
            throw AppException.BadRequest("holidays_full");
        }

        if (await db.Holidays.AnyAsync(item => item.Date == request.Date && item.Name == name, ct))
        {
            throw AppException.Conflict("holiday_exists");
        }

        var holiday = new Holiday { Name = name, Date = request.Date, Yearly = request.Yearly };
        db.Holidays.Add(holiday);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new HolidayDto(holiday.Id, holiday.Name, holiday.Date, holiday.Yearly);
    }
}

public sealed class DeleteHolidayHandler(BlueChatDbContext db, TimeProvider clock) : IRequestHandler<DeleteHoliday>
{
    public async Task Handle(DeleteHoliday request, CancellationToken ct)
    {
        var holiday = await db.Holidays.FirstOrDefaultAsync(item => item.Id == request.Id, ct) ?? throw AppException.NotFound("holiday_not_found");
        holiday.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }
}
