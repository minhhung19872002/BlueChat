using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using BlueChat.Infrastructure.Storage;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>
/// The organisation's sticker library (T-019, T-062, docs/00 D82). Microsoft documents only the policy switch ("Stickers in
/// conversations"); Teams' own stickers are Microsoft's art, which BlueChat does not copy, so the stickers here are images people
/// of the organisation add, as with custom emojis. A sticker is sent as a message holding it alone
/// (<c>&lt;span data-type="sticker" data-id="sticker:&lt;id&gt;"&gt;name&lt;/span&gt;</c>), so replies, forwarding, search and
/// retention treat it as any message. The limits are BlueChat's own.
/// </summary>
public static class StickerRules
{
    public const int MaxPerTenant = 1_000;
    public const int MaxBytes = 512 * 1024;
    public const string KeyPrefix = "sticker:";

    public static string Key(Guid id) => KeyPrefix + id.ToString("D");

    /// <summary>A name to find and read it by: 1–40 characters, no control characters, trimmed.</summary>
    public static bool IsValidName(string? name) =>
        name is not null && name.Trim() is { Length: > 0 and <= MessageContent.MaxStickerName } trimmed && !trimmed.Any(char.IsControl);
}

public sealed record StickerDto(Guid Id, string Name, string Key, Guid? CreatedBy, bool CanDelete);

/// <summary>The library and what the caller may do with it.</summary>
public sealed record StickerLibraryDto(bool Enabled, bool CanUpload, IReadOnlyList<StickerDto> Stickers);

public sealed record GetStickers : IRequest<StickerLibraryDto>;

public sealed record AddSticker(string Name, byte[] Content) : IRequest<StickerDto>;

public sealed record DeleteSticker(Guid Id) : IRequest;

public sealed record GetStickerImage(Guid Id) : IRequest<StoredObject>;

public sealed class AddStickerValidator : AbstractValidator<AddSticker>
{
    public AddStickerValidator()
    {
        RuleFor(request => request.Name).Must(StickerRules.IsValidName).WithErrorCode("sticker_name_invalid");
        RuleFor(request => request.Content).NotNull().Must(content => content.Length is > 0 and <= StickerRules.MaxBytes).WithErrorCode("sticker_image_invalid");
    }
}

public sealed class DeleteStickerValidator : AbstractValidator<DeleteSticker>
{
    public DeleteStickerValidator() => RuleFor(request => request.Id).NotEmpty();
}

public sealed class GetStickerImageValidator : AbstractValidator<GetStickerImage>
{
    public GetStickerImageValidator() => RuleFor(request => request.Id).NotEmpty();
}

internal static class StickerAccess
{
    /// <summary>Taking one out of the library: the person who added it, or an admin who may remove the organisation's emojis.</summary>
    public static bool MayDelete(ICurrentUser currentUser, Sticker sticker) =>
        sticker.CreatedBy == currentUser.UserId || currentUser.Has(Permissions.CustomEmojisDelete);
}

public sealed class GetStickersHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies) : IRequestHandler<GetStickers, StickerLibraryDto>
{
    public async Task<StickerLibraryDto> Handle(GetStickers request, CancellationToken ct)
    {
        var policy = await policies.MessagingAsync(currentUser.UserId, ct);
        if (!policy.AllowStickers)
        {
            return new StickerLibraryDto(false, false, []);
        }

        var stickers = await db.Stickers.AsNoTracking().OrderBy(item => item.Name).ToListAsync(ct);
        return new StickerLibraryDto(true, policy.AllowUploadStickers,
            stickers.Select(item => new StickerDto(item.Id, item.Name, StickerRules.Key(item.Id), item.CreatedBy, StickerAccess.MayDelete(currentUser, item))).ToList());
    }
}

public sealed class AddStickerHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies, IObjectStore objects, BcSettings settings)
    : IRequestHandler<AddSticker, StickerDto>
{
    public async Task<StickerDto> Handle(AddSticker request, CancellationToken ct)
    {
        await BlueChat.Application.Features.People.GuestRules.RequireMemberAsync(db, currentUser, ct);
        var policy = await policies.MessagingAsync(currentUser.UserId, ct);
        if (!policy.AllowStickers || !policy.AllowUploadStickers)
        {
            throw AppException.Forbidden("policy_denied");
        }

        // The type from the image's own bytes (PNG, GIF, JPEG, WebP), never from what the client claims.
        var contentType = CustomEmojiRules.SniffImage(request.Content) ?? throw AppException.BadRequest("sticker_image_invalid");
        var name = request.Name.Trim();
        var sticker = new Sticker { Name = name, ObjectKey = $"stickers/{currentUser.TenantId:N}/{Guid.CreateVersion7():N}", ContentType = contentType };
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One organisation's additions run one at a time, so the limit and the unique name hold.
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.TenantId, "sticker", ct);
        if (await db.Stickers.CountAsync(ct) >= StickerRules.MaxPerTenant)
        {
            throw AppException.BadRequest("stickers_full");
        }

        if (await db.Stickers.AnyAsync(item => item.Name == name, ct))
        {
            throw AppException.Conflict("sticker_name_taken");
        }

        await objects.PutAsync(settings.FilesBucket, sticker.ObjectKey, request.Content, contentType, ct);
        db.Stickers.Add(sticker);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new StickerDto(sticker.Id, sticker.Name, StickerRules.Key(sticker.Id), currentUser.UserId, true);
    }
}

public sealed class DeleteStickerHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit, TimeProvider clock) : IRequestHandler<DeleteSticker>
{
    public async Task Handle(DeleteSticker request, CancellationToken ct)
    {
        var sticker = await db.Stickers.FirstOrDefaultAsync(item => item.Id == request.Id, ct) ?? throw AppException.NotFound("sticker_not_found");
        if (!StickerAccess.MayDelete(currentUser, sticker))
        {
            throw AppException.Forbidden("policy_denied");
        }

        // Leaves the library; messages already sent with it keep showing it (its image stays readable).
        sticker.DeletedAt = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("sticker.delete", AuditResult.Success, currentUser.TenantId, currentUser.UserId,
            Entity: "sticker", EntityId: sticker.Id.ToString(), OldValueJson: JsonSerializer.Serialize(new { sticker.Name })), ct);
        await transaction.CommitAsync(ct);
    }
}

public sealed class GetStickerImageHandler(BlueChatDbContext db, ICurrentUser currentUser, IObjectStore objects, BcSettings settings)
    : IRequestHandler<GetStickerImage, StoredObject>
{
    public async Task<StoredObject> Handle(GetStickerImage request, CancellationToken ct)
    {
        // Deleted ones too (old messages), but only the caller's organisation's.
        var key = await db.Stickers.IgnoreQueryFilters().Where(item => item.Id == request.Id && item.TenantId == currentUser.TenantId)
            .Select(item => item.ObjectKey).FirstOrDefaultAsync(ct) ?? throw AppException.NotFound("sticker_not_found");
        return await objects.GetAsync(settings.FilesBucket, key, ct) ?? throw AppException.NotFound("sticker_not_found");
    }
}
