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
public sealed record GetPerson(Guid UserId) : IRequest<PersonDto>;

public sealed class GetPersonHandler(BlueChatDbContext db, ICurrentUser currentUser, BlueChat.Infrastructure.Compliance.InformationBarriers barriers)
    : IRequestHandler<GetPerson, PersonDto>
{
    public async Task<PersonDto> Handle(GetPerson request, CancellationToken ct)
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

        return await db.Users.AsNoTracking()
            .Where(user => user.Id == request.UserId && user.Status == UserStatus.Active && user.ExternalTenantId == null && user.BotId == null && user.ApplicationClientId == null)
            .Select(user => new PersonDto(user.Id, user.DisplayName, user.Email, user.IsGuest))
            .SingleOrDefaultAsync(ct) ?? throw AppException.NotFound("person_not_found");
    }
}
