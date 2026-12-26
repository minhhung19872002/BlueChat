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
    string? DescriptionHtml, IReadOnlyList<string>? Attendees, Guid? MeetingId = null, bool OwnerOrganizes = false,
    MeetingResponse? OwnerResponse = null, DateTimeOffset? OccurrenceStart = null, IReadOnlyList<SharedInviteeDto>? Invitees = null,
    /// <summary>It lasts whole days (T-1008), dates in <c>TimeZone</c>.</summary>
    bool AllDay = false, string? TimeZone = null);

/// <summary>Someone invited to the owner's meeting, for whoever may edit it (T-581): who, to take them off.</summary>
public sealed record SharedInviteeDto(Guid UserId, string Name);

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
        var titles = access is "titles" or "details" or "edit" or "delegate";
        var details = access is "details" or "edit" or "delegate";
        var editing = access is "edit" or "delegate";
        return shown.Select(m => new SharedEventDto(m.StartAt, m.EndAt, m.MyShowAs, titles ? m.Title : null, titles && string.Join(", ", new[] { m.Location, m.RoomName }.OfType<string>()) is { Length: > 0 } place ? place : null,
            details ? m.DescriptionHtml : null,
            details ? m.Invitees.Select(i => i.DisplayName ?? i.Email ?? "").Where(n => n.Length > 0).ToList() : null,
            editing ? m.Id : null, editing && m.OrganizerId == request.OwnerId, access == "delegate" ? m.MyResponse : null,
            editing ? m.OccurrenceStart : null,
            editing && m.OrganizerId == request.OwnerId
                ? m.Invitees.Where(i => i.UserId is not null).Select(i => new SharedInviteeDto(i.UserId!.Value, i.DisplayName ?? "")).ToList() : null,
            m.AllDay, m.TimeZone)).ToList();
    }
}

/// <summary>
/// "Can edit": "Can view, edit, and delete events." "Can delegate": also "create meeting requests and respond to invitations on your
/// behalf" (T-560; Microsoft Support "Share your calendar in Microsoft Teams", read 2026-12-15). The work runs as the calendar's owner.
/// </summary>
public sealed class SharedCalendarEditor(BlueChatDbContext db, ICurrentUser currentUser, IServiceScopeFactory scopes)
{
    public async Task<T> AsOwnerAsync<T>(Guid ownerId, bool delegateOnly, Func<IMediator, Task<T>> work, CancellationToken ct)
    {
        var settings = await db.UserSettings.AsNoTracking().Where(s => s.UserId == ownerId).Select(s => s.Settings).FirstOrDefaultAsync(ct);
        var access = settings is null || ownerId == currentUser.UserId ? null : SharedCalendarAccess.Level(settings, currentUser.UserId);
        if (access is null || !await db.Users.AnyAsync(u => u.Id == ownerId && u.Status == UserStatus.Active, ct))
        {
            throw AppException.NotFound("calendar_not_found");
        }

        if (delegateOnly ? access != "delegate" : access is not ("edit" or "delegate"))
        {
            throw AppException.Forbidden("calendar_edit_forbidden");
        }

        await using var scope = scopes.CreateAsyncScope();
        if (await scope.ServiceProvider.GetRequiredService<JobIdentity>().ActAsAsync(currentUser.TenantId, ownerId, ct) != ResolveFailure.None)
        {
            throw AppException.NotFound("calendar_not_found");
        }

        return await work(scope.ServiceProvider.GetRequiredService<IMediator>());
    }
}

public sealed record CreateMeetingFor(Guid OwnerId, CreateMeeting Meeting) : IRequest<CreatedMeetingDto>;

public sealed record CancelMeetingFor(Guid OwnerId, Guid MeetingId) : IRequest<MeetingDto>;

public sealed record RespondToMeetingFor(Guid OwnerId, RespondToMeeting Response) : IRequest<MeetingDto>;

public sealed class CreateMeetingForHandler(SharedCalendarEditor editor) : IRequestHandler<CreateMeetingFor, CreatedMeetingDto>
{
    public Task<CreatedMeetingDto> Handle(CreateMeetingFor request, CancellationToken ct) =>
        editor.AsOwnerAsync(request.OwnerId, false, mediator => mediator.Send(request.Meeting, ct), ct);
}

public sealed class CancelMeetingForHandler(SharedCalendarEditor editor) : IRequestHandler<CancelMeetingFor, MeetingDto>
{
    public Task<MeetingDto> Handle(CancelMeetingFor request, CancellationToken ct) =>
        editor.AsOwnerAsync(request.OwnerId, false, mediator => mediator.Send(new CancelMeeting(request.MeetingId), ct), ct);
}

public sealed class RespondToMeetingForHandler(SharedCalendarEditor editor) : IRequestHandler<RespondToMeetingFor, MeetingDto>
{
    public Task<MeetingDto> Handle(RespondToMeetingFor request, CancellationToken ct) =>
        editor.AsOwnerAsync(request.OwnerId, true, mediator => mediator.Send(request.Response, ct), ct);
}

/// <summary>"Can edit" (T-564): change the title or the time of a meeting the owner organises; T-569: its description (when given) and
/// people added to it. The rest stays as it is.</summary>
public sealed record UpdateMeetingFor(Guid OwnerId, Guid MeetingId, string Title, DateTimeOffset StartAt, DateTimeOffset EndAt,
    string? DescriptionHtml = null, IReadOnlyList<Guid>? AddUserIds = null, IReadOnlyList<Guid>? RemoveUserIds = null) : IRequest<MeetingDto>;

public sealed class UpdateMeetingForHandler(SharedCalendarEditor editor) : IRequestHandler<UpdateMeetingFor, MeetingDto>
{
    public Task<MeetingDto> Handle(UpdateMeetingFor request, CancellationToken ct) =>
        editor.AsOwnerAsync(request.OwnerId, false, async mediator =>
        {
            var meeting = await mediator.Send(new GetMeeting(request.MeetingId), ct);
            // T-581: people taken off it.
            var removed = request.RemoveUserIds ?? [];
            var invitees = meeting.Invitees.Where(i => i.UserId is null || !removed.Contains(i.UserId.Value))
                .Select(i => new MeetingInviteeInput(i.UserId, i.UserId is null ? i.Email : null, i.Required)).ToList();
            invitees.AddRange((request.AddUserIds ?? []).Distinct().Where(id => id != request.OwnerId && invitees.All(i => i.UserId != id))
                .Select(id => new MeetingInviteeInput(id, null, true)));
            return await mediator.Send(new UpdateMeeting(meeting.Id, request.Title, request.DescriptionHtml ?? meeting.DescriptionHtml, request.StartAt,
                request.EndAt, meeting.TimeZone, meeting.Recurrence, invitees), ct);
        }, ct);
}
