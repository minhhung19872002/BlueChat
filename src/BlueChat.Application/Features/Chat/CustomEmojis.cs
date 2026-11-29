using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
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

/// <summary>The organisation's own emojis (T-062). Microsoft Learn "Custom emojis in Microsoft Teams"
/// (learn.microsoft.com/en-us/microsoftteams/teams-custom-emojis, updated 2026-10-07, read 2026-11-30): people add them "by
/// uploading an image or GIF"; "visible to all users in the tenant"; "Up to 5,000 custom emojis can be added per tenant";
/// "Uploading custom emojis is enabled for all users by default", "the deletion of custom emojis is enabled for Admins by
/// default". File types, size and names are not stated there; the rules below are BlueChat's own (docs/00 D23).</summary>
public static class CustomEmojiRules
{
    public const int MaxPerTenant = 5_000;
    public const int MaxBytes = 256 * 1024;
    public const string KeyPrefix = "custom:";

    /// <summary>Lower-case letters, digits, "_" and "-", 2–32 characters; shown as <c>:name:</c>.</summary>
    public static bool IsValidName(string? name) =>
        name is { Length: >= 2 and <= 32 } && name.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '-');

    /// <summary>The reaction key of a custom emoji: <c>custom:&lt;id&gt;</c>.</summary>
    public static string Key(Guid id) => KeyPrefix + id.ToString("D");

    public static bool TryParseKey(string? value, out Guid id)
    {
        id = Guid.Empty;
        return value is not null && value.StartsWith(KeyPrefix, StringComparison.Ordinal) && value.Length == KeyPrefix.Length + 36
            && Guid.TryParseExact(value[KeyPrefix.Length..], "D", out id);
    }

    /// <summary>The image type from its first bytes (never from what the client claims): PNG, GIF, JPEG or WebP.</summary>
    public static string? SniffImage(ReadOnlySpan<byte> data) =>
        data.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png"
        : data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8) ? "image/gif"
        : data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg"
        : data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8) ? "image/webp"
        : null;
}

/// <summary>A reaction is one Unicode emoji, or one of the organisation's emojis by its key.</summary>
public static class Reactions
{
    public static bool IsValid(string? value) => Emoji.IsSingle(value) || CustomEmojiRules.TryParseKey(value, out _);

    /// <summary>Adding a custom emoji needs it to exist and custom emojis to be on for the caller; taking one away never does,
    /// so a reaction with a since-deleted emoji can still be removed.</summary>
    public static async Task RequireUsableAsync(BlueChatDbContext db, IPolicyResolver policies, ICurrentUser currentUser, string emoji, bool present,
        CancellationToken ct)
    {
        if (!present || !CustomEmojiRules.TryParseKey(emoji, out var id))
        {
            return;
        }

        if (!(await policies.MessagingAsync(currentUser.UserId, ct)).AllowCustomEmojis || !await db.CustomEmojis.AnyAsync(item => item.Id == id, ct))
        {
            throw AppException.BadRequest("emoji_invalid");
        }
    }
}

public sealed record CustomEmojiDto(Guid Id, string Name, string Key, Guid? CreatedBy, bool CanDelete);

/// <summary>The library and what the caller may do with it.</summary>
public sealed record CustomEmojiLibraryDto(bool Enabled, bool CanUpload, IReadOnlyList<CustomEmojiDto> Emojis);

public sealed record GetCustomEmojis : IRequest<CustomEmojiLibraryDto>;

public sealed record AddCustomEmoji(string Name, byte[] Content) : IRequest<CustomEmojiDto>;

public sealed record DeleteCustomEmoji(Guid Id) : IRequest;

public sealed record GetCustomEmojiImage(Guid Id) : IRequest<StoredObject>;

public sealed class AddCustomEmojiValidator : AbstractValidator<AddCustomEmoji>
{
    public AddCustomEmojiValidator()
    {
        RuleFor(request => request.Name).Must(CustomEmojiRules.IsValidName).WithErrorCode("custom_emoji_name_invalid");
        RuleFor(request => request.Content).NotNull().Must(content => content.Length is > 0 and <= CustomEmojiRules.MaxBytes)
            .WithErrorCode("custom_emoji_image_invalid");
    }
}

public sealed class DeleteCustomEmojiValidator : AbstractValidator<DeleteCustomEmoji>
{
    public DeleteCustomEmojiValidator() => RuleFor(request => request.Id).NotEmpty();
}

public sealed class GetCustomEmojiImageValidator : AbstractValidator<GetCustomEmojiImage>
{
    public GetCustomEmojiImageValidator() => RuleFor(request => request.Id).NotEmpty();
}

internal static class CustomEmojiAccess
{
    /// <summary>Deleting: the messaging policy's "Delete custom emojis", or the admin permission.</summary>
    public static async Task<bool> MayDeleteAsync(IPolicyResolver policies, ICurrentUser currentUser, CancellationToken ct) =>
        currentUser.Has(Permissions.CustomEmojisDelete) || (await policies.MessagingAsync(currentUser.UserId, ct)).AllowDeleteCustomEmojis;
}

public sealed class GetCustomEmojisHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies)
    : IRequestHandler<GetCustomEmojis, CustomEmojiLibraryDto>
{
    public async Task<CustomEmojiLibraryDto> Handle(GetCustomEmojis request, CancellationToken ct)
    {
        var policy = await policies.MessagingAsync(currentUser.UserId, ct);
        if (!policy.AllowCustomEmojis)
        {
            return new CustomEmojiLibraryDto(false, false, []);
        }

        var mayDelete = await CustomEmojiAccess.MayDeleteAsync(policies, currentUser, ct);
        var emojis = await db.CustomEmojis.AsNoTracking().OrderBy(item => item.Name).ToListAsync(ct);
        return new CustomEmojiLibraryDto(true, policy.AllowUploadCustomEmojis,
            emojis.Select(item => new CustomEmojiDto(item.Id, item.Name, CustomEmojiRules.Key(item.Id), item.CreatedBy, mayDelete)).ToList());
    }
}

public sealed class AddCustomEmojiHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies, IObjectStore objects,
    BcSettings settings) : IRequestHandler<AddCustomEmoji, CustomEmojiDto>
{
    public async Task<CustomEmojiDto> Handle(AddCustomEmoji request, CancellationToken ct)
    {
        var policy = await policies.MessagingAsync(currentUser.UserId, ct);
        if (!policy.AllowCustomEmojis || !policy.AllowUploadCustomEmojis)
        {
            throw AppException.Forbidden("policy_denied");
        }

        var contentType = CustomEmojiRules.SniffImage(request.Content) ?? throw AppException.BadRequest("custom_emoji_image_invalid");
        var emoji = new CustomEmoji { Name = request.Name, ObjectKey = $"custom-emojis/{currentUser.TenantId:N}/{Guid.CreateVersion7():N}", ContentType = contentType };
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One tenant's additions run one at a time, so the limit and the unique name hold.
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.TenantId, "custom-emoji", ct);
        if (await db.CustomEmojis.CountAsync(ct) >= CustomEmojiRules.MaxPerTenant)
        {
            throw AppException.BadRequest("custom_emojis_full");
        }

        if (await db.CustomEmojis.AnyAsync(item => item.Name == request.Name, ct))
        {
            throw AppException.Conflict("custom_emoji_name_taken");
        }

        await objects.PutAsync(settings.FilesBucket, emoji.ObjectKey, request.Content, contentType, ct);
        db.CustomEmojis.Add(emoji);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new CustomEmojiDto(emoji.Id, emoji.Name, CustomEmojiRules.Key(emoji.Id), currentUser.UserId, await CustomEmojiAccess.MayDeleteAsync(policies, currentUser, ct));
    }
}

public sealed class DeleteCustomEmojiHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies, AuditWriter audit, TimeProvider clock)
    : IRequestHandler<DeleteCustomEmoji>
{
    public async Task Handle(DeleteCustomEmoji request, CancellationToken ct)
    {
        if (!await CustomEmojiAccess.MayDeleteAsync(policies, currentUser, ct))
        {
            throw AppException.Forbidden("policy_denied");
        }

        var emoji = await db.CustomEmojis.FirstOrDefaultAsync(item => item.Id == request.Id, ct) ?? throw AppException.NotFound("custom_emoji_not_found");
        // Leaves the picker; reactions already made with it keep showing it (its image stays readable).
        emoji.DeletedAt = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("custom_emoji.delete", AuditResult.Success, currentUser.TenantId, currentUser.UserId,
            Entity: "custom_emoji", EntityId: emoji.Id.ToString(), OldValueJson: System.Text.Json.JsonSerializer.Serialize(new { emoji.Name })), ct);
        await transaction.CommitAsync(ct);
    }
}

public sealed class GetCustomEmojiImageHandler(BlueChatDbContext db, ICurrentUser currentUser, IObjectStore objects, BcSettings settings)
    : IRequestHandler<GetCustomEmojiImage, StoredObject>
{
    public async Task<StoredObject> Handle(GetCustomEmojiImage request, CancellationToken ct)
    {
        // Deleted ones too (old reactions), but only the caller's tenant: the tenant filter stays, the deleted filter does not.
        var key = await db.CustomEmojis.IgnoreQueryFilters().Where(item => item.Id == request.Id && item.TenantId == currentUser.TenantId)
            .Select(item => item.ObjectKey).FirstOrDefaultAsync(ct) ?? throw AppException.NotFound("custom_emoji_not_found");
        return await objects.GetAsync(settings.FilesBucket, key, ct) ?? throw AppException.NotFound("custom_emoji_not_found");
    }
}
