using BlueChat.Infrastructure.Common;
using FluentValidation;
using BlueChat.Application.Features.Me;
using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// Sharing my calendar with people in my organisation (T-557; Microsoft Support "Share your calendar in Microsoft Teams", read 2026-12-15):
/// "Can view when I'm busy" (only the time blocked out), "Can view titles and locations", "Can view all details" (descriptions and
/// attendees). The choice is in my settings (<see cref="UserSettingsDto.CalendarShares"/>).
/// </summary>
public sealed record SharedCalendarDto(Guid UserId, string DisplayName, string Access);

/// <summary>One event of someone else's calendar, with only what their share lets me see.</summary>
public sealed record SharedEventDto(DateTimeOffset StartAt, DateTimeOffset EndAt, MeetingShowAs ShowAs, string? Title, string? Location,
    string? DescriptionHtml, IReadOnlyList<string>? Attendees);

public sealed record GetCalendarsSharedWithMe : IRequest<IReadOnlyList<SharedCalendarDto>>;

/// <summary>Someone's calendar as far as I may see it (T-558): shared with me by name or with the whole organisation; 404 otherwise.</summary>
public sealed record GetSharedCalendarInfo(Guid OwnerId) : IRequest<SharedCalendarDto>;

public sealed class GetSharedCalendarInfoHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetSharedCalendarInfo, SharedCalendarDto>
{
    public async Task<SharedCalendarDto> Handle(GetSharedCalendarInfo request, CancellationToken ct)
    {
        var settings = await db.UserSettings.AsNoTracking().Where(s => s.UserId == request.OwnerId).Select(s => s.Settings).FirstOrDefaultAsync(ct);
        var access = settings is null || request.OwnerId == currentUser.UserId ? null : SharedCalendarAccess.LevelWithOrg(settings, currentUser.UserId);
        var name = await db.Users.Where(u => u.Id == request.OwnerId && u.Status == UserStatus.Active).Select(u => u.DisplayName).FirstOrDefaultAsync(ct);
        return access is null || name is null ? throw AppException.NotFound("calendar_not_found") : new SharedCalendarDto(request.OwnerId, name, access);
    }
}

public sealed record GetSharedCalendar(Guid OwnerId, DateTimeOffset From, DateTimeOffset To) : IRequest<IReadOnlyList<SharedEventDto>>;

public sealed class GetCalendarsSharedWithMeHandler(BlueChatDbContext db, ICurrentUser currentUser)
    : IRequestHandler<GetCalendarsSharedWithMe, IReadOnlyList<SharedCalendarDto>>
{
    public async Task<IReadOnlyList<SharedCalendarDto>> Handle(GetCalendarsSharedWithMe request, CancellationToken ct)
    {
        var mine = currentUser.UserId.ToString();
        var rows = await db.UserSettings.FromSqlInterpolated($"SELECT * FROM org.user_settings WHERE settings -> 'calendarShares' ? {mine}")
            .AsNoTracking().ToListAsync(ct);
        var owners = rows.Select(r => (r.UserId, Access: SharedCalendarAccess.Level(r.Settings, currentUser.UserId))).Where(o => o.Access is not null).ToList();
        var ids = owners.Select(o => o.UserId).ToList();
        var names = await db.Users.Where(u => ids.Contains(u.Id) && u.Status == UserStatus.Active).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        return owners.Where(o => names.ContainsKey(o.UserId)).Select(o => new SharedCalendarDto(o.UserId, names[o.UserId], o.Access!))
            .OrderBy(o => o.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}

public static class SharedCalendarAccess
{
    /// <summary>The access the settings JSON gives <paramref name="viewer"/> by name, or null.</summary>
    public static string? Level(string settingsJson, Guid viewer)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(settingsJson);
        return doc.RootElement.TryGetProperty("calendarShares", out var shares) && shares.ValueKind == System.Text.Json.JsonValueKind.Object
            && shares.TryGetProperty(viewer.ToString(), out var level) && level.ValueKind == System.Text.Json.JsonValueKind.String
            && UserSettingsDto.CalendarAccessLevels.Contains(level.GetString()) ? level.GetString() : null;
    }

    /// <summary>The access by name, else what the owner lets everyone in the organisation see (T-558), or null.</summary>
    public static string? LevelWithOrg(string settingsJson, Guid viewer)
    {
        if (Level(settingsJson, viewer) is { } named)
        {
            return named;
        }

        using var doc = System.Text.Json.JsonDocument.Parse(settingsJson);
        return doc.RootElement.TryGetProperty("calendarOrgAccess", out var org) && org.ValueKind == System.Text.Json.JsonValueKind.String
            && UserSettingsDto.CalendarAccessLevels.Contains(org.GetString()) ? org.GetString() : null;
    }
}

public sealed class GetSharedCalendarValidator : AbstractValidator<GetSharedCalendar>
{
    public GetSharedCalendarValidator()
    {
        RuleFor(x => x.OwnerId).NotEmpty();
        RuleFor(x => x).Must(x => x.To > x.From && x.To - x.From <= TimeSpan.FromDays(62)).WithErrorCode("meeting_range_invalid");
    }
}

public sealed class GetSharedCalendarHandler(BlueChatDbContext db, ICurrentUser currentUser, IServiceScopeFactory scopes)
    : IRequestHandler<GetSharedCalendar, IReadOnlyList<SharedEventDto>>
{
    public async Task<IReadOnlyList<SharedEventDto>> Handle(GetSharedCalendar request, CancellationToken ct)
    {
        // Not shared with me: as if there were no such calendar.
        var settings = await db.UserSettings.AsNoTracking().Where(s => s.UserId == request.OwnerId).Select(s => s.Settings).FirstOrDefaultAsync(ct);
        var access = settings is null || request.OwnerId == currentUser.UserId ? null : SharedCalendarAccess.LevelWithOrg(settings, currentUser.UserId);
        if (access is null || !await db.Users.AnyAsync(u => u.Id == request.OwnerId && u.Status == UserStatus.Active, ct))
        {
            throw AppException.NotFound("calendar_not_found");
        }

        // Their calendar as they see it, read as them.
        await using var scope = scopes.CreateAsyncScope();
        if (await scope.ServiceProvider.GetRequiredService<JobIdentity>().ActAsAsync(currentUser.TenantId, request.OwnerId, ct) != ResolveFailure.None)
        {
            throw AppException.NotFound("calendar_not_found");
        }

        var meetings = await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new GetMyMeetings(request.From, request.To), ct);
        var shown = meetings.Where(m => !m.Cancelled && m.MyResponse != MeetingResponse.Declined).ToList();
        var titles = access is "titles" or "details";
        var details = access == "details";
        return shown.Select(m => new SharedEventDto(m.StartAt, m.EndAt, m.MyShowAs, titles ? m.Title : null, titles ? m.RoomName : null,
            details ? m.DescriptionHtml : null,
            details ? m.Invitees.Select(i => i.DisplayName ?? i.Email ?? "").Where(n => n.Length > 0).ToList() : null)).ToList();
    }
}
