using BlueChat.Application.Features.Chat;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Storage;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// Branded meeting reactions (T-341; Microsoft Support "Use meeting themes in Microsoft Teams", read 2026-12-13: "branded reactions,
/// customized by your org"; "select React in the meeting controls to open the branded reactions alongside the regular Teams reactions";
/// "If your IT admin uploaded branded reactions, they'll be available for you to use automatically"). Uploaded by admins who edit
/// policies; everyone in the organisation sees them in a meeting. The count, size and names are not stated there; the rules below are
/// BlueChat's own (docs/00 D127). In a call a branded reaction travels as its id (32 hex digits).
/// </summary>
public static class BrandedReactionRules
{
    public const int MaxPerTenant = 10;
    public const int MaxBytes = 256 * 1024;
}

public sealed record BrandedReactionDto(Guid Id, string Name, string Key);

public sealed record GetBrandedReactions : IRequest<IReadOnlyList<BrandedReactionDto>>;

public sealed record AddBrandedReaction(string Name, byte[] Content) : IRequest<BrandedReactionDto>;

public sealed record DeleteBrandedReaction(Guid Id) : IRequest;

public sealed record GetBrandedReactionImage(Guid Id) : IRequest<StoredObject>;

public sealed class AddBrandedReactionValidator : AbstractValidator<AddBrandedReaction>
{
    public AddBrandedReactionValidator()
    {
        RuleFor(request => request.Name).Must(CustomEmojiRules.IsValidName).WithErrorCode("branded_reaction_name_invalid");
        RuleFor(request => request.Content).NotNull().Must(content => content.Length is > 0 and <= BrandedReactionRules.MaxBytes)
            .WithErrorCode("branded_reaction_image_invalid");
    }
}

public sealed class GetBrandedReactionsHandler(BlueChatDbContext db) : IRequestHandler<GetBrandedReactions, IReadOnlyList<BrandedReactionDto>>
{
    public async Task<IReadOnlyList<BrandedReactionDto>> Handle(GetBrandedReactions request, CancellationToken ct) =>
        (await db.BrandedReactions.AsNoTracking().OrderBy(item => item.CreatedAt).ToListAsync(ct))
            .Select(item => new BrandedReactionDto(item.Id, item.Name, item.Id.ToString("N"))).ToList();
}

public sealed class AddBrandedReactionHandler(BlueChatDbContext db, ICurrentUser currentUser, IObjectStore objects, BcSettings settings)
    : IRequestHandler<AddBrandedReaction, BrandedReactionDto>
{
    public async Task<BrandedReactionDto> Handle(AddBrandedReaction request, CancellationToken ct)
    {
        var contentType = CustomEmojiRules.SniffImage(request.Content) ?? throw AppException.BadRequest("branded_reaction_image_invalid");
        var reaction = new BrandedReaction { Name = request.Name, ObjectKey = $"branded-reactions/{currentUser.TenantId:N}/{Guid.CreateVersion7():N}", ContentType = contentType };
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One tenant's additions run one at a time, so the limit and the unique name hold.
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.TenantId, "branded-reaction", ct);
        if (await db.BrandedReactions.CountAsync(ct) >= BrandedReactionRules.MaxPerTenant)
        {
            throw AppException.BadRequest("branded_reactions_full");
        }

        if (await db.BrandedReactions.AnyAsync(item => item.Name == request.Name, ct))
        {
            throw AppException.Conflict("branded_reaction_name_taken");
        }

        await objects.PutAsync(settings.FilesBucket, reaction.ObjectKey, request.Content, contentType, ct);
        db.BrandedReactions.Add(reaction);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new BrandedReactionDto(reaction.Id, reaction.Name, reaction.Id.ToString("N"));
    }
}

public sealed class DeleteBrandedReactionHandler(BlueChatDbContext db, TimeProvider clock) : IRequestHandler<DeleteBrandedReaction>
{
    public async Task Handle(DeleteBrandedReaction request, CancellationToken ct)
    {
        var reaction = await db.BrandedReactions.FirstOrDefaultAsync(item => item.Id == request.Id, ct) ?? throw AppException.NotFound("branded_reaction_not_found");
        // Leaves the meeting controls; its image stays readable for a reaction already on its way.
        reaction.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }
}

public sealed class GetBrandedReactionImageHandler(BlueChatDbContext db, ICurrentUser currentUser, IObjectStore objects, BcSettings settings)
    : IRequestHandler<GetBrandedReactionImage, StoredObject>
{
    public async Task<StoredObject> Handle(GetBrandedReactionImage request, CancellationToken ct)
    {
        var item = await db.BrandedReactions.IgnoreQueryFilters().Where(r => r.Id == request.Id && r.TenantId == currentUser.TenantId)
            .Select(r => new { r.ObjectKey, r.ContentType }).FirstOrDefaultAsync(ct) ?? throw AppException.NotFound("branded_reaction_not_found");
        var stored = await objects.GetAsync(settings.FilesBucket, item.ObjectKey, ct) ?? throw AppException.NotFound("branded_reaction_not_found");
        return stored with { ContentType = item.ContentType };
    }
}
