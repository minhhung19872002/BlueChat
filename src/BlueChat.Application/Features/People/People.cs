using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.People;

public sealed record PersonDto(Guid UserId, string DisplayName, string? Email, bool IsGuest);

/// <summary>Finds active people of the caller's organisation by name or e-mail, ignoring case and accents, for starting
/// chats and adding members. Until the BlueID directory exists (docs/00 Z1, B3) the source is the user cache, so only
/// people who have signed in at least once are found. Guests cannot browse the directory.</summary>
public sealed record SearchPeople(string Query, int Limit = 20) : IRequest<IReadOnlyList<PersonDto>>;

public sealed class SearchPeopleValidator : AbstractValidator<SearchPeople>
{
    public SearchPeopleValidator()
    {
        // NUL cannot be sent to PostgreSQL as text; such a query is refused rather than failing on the server.
        RuleFor(request => request.Query).NotNull().Must(query => query.Trim().Length is >= 1 and <= 100 && !query.Contains('\0'))
            .WithErrorCode("search_invalid");
        RuleFor(request => request.Limit).InclusiveBetween(1, 50);
    }
}

public sealed class SearchPeopleHandler(BlueChatDbContext db, ICurrentUser currentUser, BlueChat.Infrastructure.Compliance.InformationBarriers barriers)
    : IRequestHandler<SearchPeople, IReadOnlyList<PersonDto>>
{
    public async Task<IReadOnlyList<PersonDto>> Handle(SearchPeople request, CancellationToken ct)
    {
        var isGuest = await db.Users.Where(user => user.Id == currentUser.UserId).Select(user => user.IsGuest).SingleAsync(ct);
        if (isGuest)
        {
            throw AppException.Forbidden();
        }

        var pattern = LikePattern.Contains(request.Query.Trim());
        // Information barriers: people the caller may not reach "aren't visible in the people picker".
        var hidden = (await barriers.BlockedForAsync(currentUser.UserId, ct)).ToList();
        return await db.Users.AsNoTracking()
            // People of other organisations (D88) are reached by their full address, not listed.
            .Where(user => user.Id != currentUser.UserId && user.Status == UserStatus.Active && !hidden.Contains(user.Id) && user.ExternalTenantId == null && user.BotId == null && user.ApplicationClientId == null
                && (EF.Functions.Like(BlueChatDbContext.Fold(user.DisplayName), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter)
                    || (user.Email != null && EF.Functions.Like(BlueChatDbContext.Fold(user.Email), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter))))
            .OrderBy(user => user.DisplayName).ThenBy(user => user.Id)
            .Take(request.Limit)
            .Select(user => new PersonDto(user.Id, user.DisplayName, user.Email, user.IsGuest))
            .ToListAsync(ct);
    }
}

/// <summary>
/// One person of my organisation for their profile card (T-344): name, email, guest or not. The same rules as the people picker: not for
/// guests, not across an information barrier, not people of other organisations, apps or bots.
/// </summary>
public sealed record GetPerson(Guid UserId) : IRequest<PersonProfileDto>;

/// <summary>Someone in the organisation chart of a profile card (T-344): name and job title.</summary>
public sealed record OrgPersonDto(Guid UserId, string DisplayName, string? JobTitle);

/// <summary>
/// A profile card's person (T-344) with their place in the organisation, as BlueID has it: department, job title, their managers up the
/// chain (nearest first, at most 10) and the people who report to them (at most 50). Microsoft Support "What's new in Microsoft Teams",
/// March 2026 (read 2026-12-13): profile cards gain "Navigate to org chart". Managers and reports follow the same visibility rules as the
/// person (active, this organisation, not across an information barrier).
/// </summary>
/// <para><c>TimeZone</c> (T-480): the person's own time zone (Settings), else the one of the work hours they set, so the card shows their local time;
/// null when neither says: a guess would be wrong for most (BUG-303, docs/00 D145).
/// Microsoft Support "Show your hybrid-work location, availability to meet, work hours, and more" (read 2026-12-14): the card's local
/// time follows the cardholder's time zone setting.</para>
public sealed record PersonProfileDto(Guid UserId, string DisplayName, string? Email, bool IsGuest, string? Department, string? JobTitle,
    IReadOnlyList<OrgPersonDto> Managers, IReadOnlyList<OrgPersonDto> DirectReports, string? TimeZone = null, WorkHoursDto? WorkHours = null,
    bool NamePronunciation = false);

/// <summary>Their work hours (T-484): minutes after midnight, the days as bits (Sunday bit 0), in the time zone they set them in.</summary>
public sealed record WorkHoursDto(int StartMinute, int EndMinute, int Days, string TimeZone, IReadOnlyList<int>? ByDay = null);

public sealed class GetPersonHandler(BlueChatDbContext db, ICurrentUser currentUser, BlueChat.Infrastructure.Compliance.InformationBarriers barriers)
    : IRequestHandler<GetPerson, PersonProfileDto>
{
    public async Task<PersonProfileDto> Handle(GetPerson request, CancellationToken ct)
    {
        var isGuest = await db.Users.Where(user => user.Id == currentUser.UserId).Select(user => user.IsGuest).SingleAsync(ct);
        if (isGuest)
        {
            throw AppException.Forbidden();
        }

        var hidden = await barriers.BlockedForAsync(currentUser.UserId, ct);
        if (hidden.Contains(request.UserId))
        {
            throw AppException.NotFound("person_not_found");
        }

        var hiddenIds = hidden.ToList();
        var visible = db.Users.AsNoTracking().Where(user => user.Status == UserStatus.Active && user.ExternalTenantId == null && user.BotId == null
            && user.ApplicationClientId == null && !hiddenIds.Contains(user.Id));
        var person = await visible.Where(user => user.Id == request.UserId)
            .Select(user => new { user.Id, user.DisplayName, user.Email, user.IsGuest, user.Department, user.JobTitle, user.ManagerId })
            .SingleOrDefaultAsync(ct) ?? throw AppException.NotFound("person_not_found");

        // Up the chain one manager at a time, stopping at a loop, someone not visible, or ten levels.
        var managers = new List<OrgPersonDto>();
        var seen = new HashSet<Guid> { person.Id };
        var next = person.ManagerId;
        while (next is { } managerId && managers.Count < 10 && seen.Add(managerId))
        {
            var manager = await visible.Where(user => user.Id == managerId).Select(user => new { user.Id, user.DisplayName, user.JobTitle, user.ManagerId })
                .SingleOrDefaultAsync(ct);
            if (manager is null)
            {
                break;
            }

            managers.Add(new OrgPersonDto(manager.Id, manager.DisplayName, manager.JobTitle));
            next = manager.ManagerId;
        }

        var reports = await visible.Where(user => user.ManagerId == person.Id).OrderBy(user => user.DisplayName).ThenBy(user => user.Id).Take(50)
            .Select(user => new OrgPersonDto(user.Id, user.DisplayName, user.JobTitle)).ToListAsync(ct);
        var settings = await db.UserSettings.AsNoTracking().Where(item => item.UserId == person.Id).Select(item => item.Settings).FirstOrDefaultAsync(ct);
        var own = settings is null ? null : System.Text.Json.JsonSerializer.Deserialize<Me.UserSettingsDto>(settings, Me.UserSettingsDto.Json)?.TimeZone;
        var hours = await db.PresenceSettings.AsNoTracking().Where(item => item.UserId == person.Id && item.WorkDays != null)
            .Select(item => new { item.WorkStartMinute, item.WorkEndMinute, item.WorkDays, item.WorkPlanTimeZone, item.WorkHoursByDay }).FirstOrDefaultAsync(ct);
        var workHours = hours is { WorkStartMinute: { } start, WorkEndMinute: { } end, WorkDays: { } days }
            ? new WorkHoursDto(start, end, days, hours.WorkPlanTimeZone ?? "UTC",
                BlueChat.Application.Features.Presence.PresenceRules.ReadHoursByDay(new PresenceSettings { WorkHoursByDay = hours.WorkHoursByDay }))
            : null;
        var zone = own ?? (workHours is null ? null : hours!.WorkPlanTimeZone);
        // A recording of how they say their name (T-751), while the organisation has name pronunciation on.
        var pronunciation = await NamePronunciationRules.OnAsync(db, ct) && await db.NamePronunciations.AnyAsync(item => item.UserId == person.Id, ct);
        return new PersonProfileDto(person.Id, person.DisplayName, person.Email, person.IsGuest, person.Department, person.JobTitle, managers, reports, zone,
            workHours, pronunciation);
    }
}

/// <summary>A directory group found for the new chat's "To", with the people a chat with it would take in (T-635).</summary>
public sealed record ChatGroupDto(Guid Id, string DisplayName, string? Mail, IReadOnlyList<PersonDto> People);

/// <summary>"Chat with groups" (T-635): directory groups whose name or address contains the text, each with its active members of
/// the organisation the caller may reach (at most 250, the recipient limit), as the caller's messaging policy allows.</summary>
public sealed record SearchChatGroups(string Query) : IRequest<IReadOnlyList<ChatGroupDto>>;

public sealed class SearchChatGroupsValidator : AbstractValidator<SearchChatGroups>
{
    public SearchChatGroupsValidator() =>
        RuleFor(request => request.Query).NotNull().Must(query => query.Trim().Length is >= 1 and <= 100 && !query.Contains('\0'))
            .WithErrorCode("search_invalid");
}

public sealed class SearchChatGroupsHandler(BlueChatDbContext db, ICurrentUser currentUser, BlueChat.Infrastructure.Compliance.InformationBarriers barriers,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies) : IRequestHandler<SearchChatGroups, IReadOnlyList<ChatGroupDto>>
{
    public const int MaxGroups = 10;

    public async Task<IReadOnlyList<ChatGroupDto>> Handle(SearchChatGroups request, CancellationToken ct)
    {
        if (await db.Users.Where(user => user.Id == currentUser.UserId).Select(user => user.IsGuest).SingleAsync(ct)
            || !(await policies.MessagingAsync(currentUser.UserId, ct)).AllowChatWithGroup)
        {
            throw AppException.Forbidden("policy_denied");
        }

        var pattern = LikePattern.Contains(request.Query.Trim());
        var groups = await db.DirectoryGroups.AsNoTracking()
            .Where(g => EF.Functions.Like(BlueChatDbContext.Fold(g.DisplayName), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter)
                || (g.Mail != null && EF.Functions.Like(BlueChatDbContext.Fold(g.Mail), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter)))
            .OrderBy(g => g.DisplayName).ThenBy(g => g.Id).Take(MaxGroups)
            .Select(g => new { g.Id, g.DisplayName, g.Mail }).ToListAsync(ct);
        var ids = groups.Select(g => g.Id).ToList();
        var hidden = (await barriers.BlockedForAsync(currentUser.UserId, ct)).ToList();
        var members = await (
            from member in db.DirectoryGroupMembers.AsNoTracking()
            join user in db.Users.AsNoTracking() on member.UserId equals user.Id
            where ids.Contains(member.GroupId) && user.Id != currentUser.UserId && user.Status == UserStatus.Active && !hidden.Contains(user.Id)
                && user.ExternalTenantId == null && user.BotId == null && user.ApplicationClientId == null
            orderby user.DisplayName, user.Id
            select new { member.GroupId, Person = new PersonDto(user.Id, user.DisplayName, user.Email, user.IsGuest) }).ToListAsync(ct);
        return groups.Select(g => new ChatGroupDto(g.Id, g.DisplayName, g.Mail,
                members.Where(m => m.GroupId == g.Id).Select(m => m.Person).Take(BlueChat.Application.Features.Chat.ChatLimits.MaxGroupChatMembers).ToList()))
            .Where(g => g.People.Count > 0).ToList();
    }
}
