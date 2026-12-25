using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.People;

/// <summary>Who of these people has a photo in BlueID, and its version (T-968); those without one are left out.</summary>
public sealed record GetPersonPhotos(IReadOnlyList<Guid> UserIds) : IRequest<IReadOnlyList<PersonPhotoDto>>;

public sealed record PersonPhotoDto(Guid UserId, string Version);

/// <summary>A person's photo in one of BlueID's sizes.</summary>
public sealed record GetPersonPhoto(Guid UserId, int Size) : IRequest<PersonPhoto>;

public sealed class GetPersonPhotosValidator : AbstractValidator<GetPersonPhotos>
{
    public GetPersonPhotosValidator() => RuleFor(request => request.UserIds).NotNull().Must(ids => ids.Count is >= 1 and <= 100).WithErrorCode("search_invalid");
}

public sealed class GetPersonPhotoValidator : AbstractValidator<GetPersonPhoto>
{
    public GetPersonPhotoValidator() => RuleFor(request => request.Size).Must(size => PersonPhotos.Sizes.Contains(size)).WithErrorCode("search_invalid");
}

internal static class PhotoRules
{
    /// <summary>The same rules as a profile card: not for guests, not across an information barrier; one's own always.</summary>
    public static async Task<IQueryable<UserCache>> VisibleAsync(BlueChatDbContext db, ICurrentUser me, BlueChat.Infrastructure.Compliance.InformationBarriers barriers,
        CancellationToken ct)
    {
        var people = db.Users.AsNoTracking().Where(user => user.AvatarKey != null && user.Status == UserStatus.Active);
        if (await db.Users.Where(user => user.Id == me.UserId).Select(user => user.IsGuest).SingleAsync(ct))
        {
            return people.Where(user => user.Id == me.UserId);
        }

        var hidden = (await barriers.BlockedForAsync(me.UserId, ct)).ToList();
        return people.Where(user => !hidden.Contains(user.Id));
    }
}

public sealed class GetPersonPhotosHandler(BlueChatDbContext db, ICurrentUser currentUser, BlueChat.Infrastructure.Compliance.InformationBarriers barriers)
    : IRequestHandler<GetPersonPhotos, IReadOnlyList<PersonPhotoDto>>
{
    public async Task<IReadOnlyList<PersonPhotoDto>> Handle(GetPersonPhotos request, CancellationToken ct)
    {
        var ids = request.UserIds.Distinct().ToList();
        return await (await PhotoRules.VisibleAsync(db, currentUser, barriers, ct)).Where(user => ids.Contains(user.Id))
            .Select(user => new PersonPhotoDto(user.Id, user.AvatarKey!)).ToListAsync(ct);
    }
}

public sealed class GetPersonPhotoHandler(BlueChatDbContext db, ICurrentUser currentUser, BlueChat.Infrastructure.Compliance.InformationBarriers barriers,
    PersonPhotos photos) : IRequestHandler<GetPersonPhoto, PersonPhoto>
{
    public async Task<PersonPhoto> Handle(GetPersonPhoto request, CancellationToken ct)
    {
        var person = await (await PhotoRules.VisibleAsync(db, currentUser, barriers, ct)).Where(user => user.Id == request.UserId)
            .Select(user => new { user.BlueIdUserId, user.AvatarKey, Tenant = db.Tenants.Where(t => t.Id == user.TenantId).Select(t => t.BlueIdTenantId).First() })
            .SingleOrDefaultAsync(ct) ?? throw AppException.NotFound("person_not_found");
        return await photos.GetAsync(person.Tenant, person.BlueIdUserId, person.AvatarKey!, request.Size, ct) ?? throw AppException.NotFound("person_not_found");
    }
}
