using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Storage;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.People;

/// <summary>
/// Name pronunciation (T-751; Microsoft Support "Record and display your name pronunciation on your profile card", read 2026-12-20):
/// "If your administrator has turned on name pronunciation in your organization, you have the option to include it on your profile card";
/// "The maximum length is 10 seconds"; save, preview, retake, or delete it. Others play it from the person's profile card.
/// </summary>
public static class NamePronunciationRules
{
    /// <summary>Ten seconds of Opus in WebM or Ogg, or AAC in MP4, as browsers record it, is far below this.</summary>
    public const int MaxBytes = 512 * 1024;

    /// <summary>The audio container by its first bytes: WebM/Matroska, Ogg or MP4; anything else is refused.</summary>
    public static string? SniffAudio(byte[] content) =>
        content.Length >= 12 && content[0] == 0x1A && content[1] == 0x45 && content[2] == 0xDF && content[3] == 0xA3 ? "audio/webm"
        : content.Length >= 12 && content[0] == (byte)'O' && content[1] == (byte)'g' && content[2] == (byte)'g' && content[3] == (byte)'S' ? "audio/ogg"
        : content.Length >= 12 && content[4] == (byte)'f' && content[5] == (byte)'t' && content[6] == (byte)'y' && content[7] == (byte)'p' ? "audio/mp4"
        : null;

    public static async Task<bool> OnAsync(BlueChatDbContext db, CancellationToken ct) =>
        !await db.Tenants.AsNoTracking().Select(tenant => tenant.NamePronunciationOff).FirstOrDefaultAsync(ct);
}

public sealed record SetNamePronunciation(byte[] Content) : IRequest;

public sealed record DeleteNamePronunciation : IRequest;

public sealed record GetNamePronunciation(Guid UserId) : IRequest<StoredObject>;

public sealed class SetNamePronunciationValidator : AbstractValidator<SetNamePronunciation>
{
    public SetNamePronunciationValidator() =>
        RuleFor(request => request.Content).NotEmpty().Must(content => content.Length <= NamePronunciationRules.MaxBytes)
            .WithErrorCode("name_pronunciation_too_large");
}

public sealed class GetNamePronunciationValidator : AbstractValidator<GetNamePronunciation>
{
    public GetNamePronunciationValidator() => RuleFor(request => request.UserId).NotEmpty();
}

public sealed class SetNamePronunciationHandler(BlueChatDbContext db, ICurrentUser currentUser, IObjectStore objects, BcSettings settings, TimeProvider clock)
    : IRequestHandler<SetNamePronunciation>
{
    public async Task Handle(SetNamePronunciation request, CancellationToken ct)
    {
        if (!await NamePronunciationRules.OnAsync(db, ct))
        {
            throw AppException.Forbidden("name_pronunciation_off");
        }

        var contentType = NamePronunciationRules.SniffAudio(request.Content) ?? throw AppException.BadRequest("name_pronunciation_audio_invalid");
        var recording = new NamePronunciation
        {
            UserId = currentUser.UserId, ObjectKey = $"name-pronunciations/{currentUser.TenantId:N}/{Guid.CreateVersion7():N}", ContentType = contentType,
        };
        await objects.PutAsync(settings.FilesBucket, recording.ObjectKey, request.Content, contentType, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.UserId, "name-pronunciation", ct);
        // A new recording replaces the one before ("To record a new audio clip, select the microphone icon").
        foreach (var old in await db.NamePronunciations.Where(item => item.UserId == currentUser.UserId).ToListAsync(ct))
        {
            old.DeletedAt = clock.GetUtcNow();
        }

        await db.SaveChangesAsync(ct);
        db.NamePronunciations.Add(recording);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}

public sealed class DeleteNamePronunciationHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IRequestHandler<DeleteNamePronunciation>
{
    public async Task Handle(DeleteNamePronunciation request, CancellationToken ct)
    {
        foreach (var old in await db.NamePronunciations.Where(item => item.UserId == currentUser.UserId).ToListAsync(ct))
        {
            old.DeletedAt = clock.GetUtcNow();
        }

        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Someone's recording, for whoever may see their profile card (same organisation, not across an information barrier, not a guest).</summary>
public sealed class GetNamePronunciationHandler(BlueChatDbContext db, ICurrentUser currentUser, IObjectStore objects, BcSettings settings,
    BlueChat.Infrastructure.Compliance.InformationBarriers barriers) : IRequestHandler<GetNamePronunciation, StoredObject>
{
    public async Task<StoredObject> Handle(GetNamePronunciation request, CancellationToken ct)
    {
        if (request.UserId != currentUser.UserId)
        {
            var isGuest = await db.Users.Where(user => user.Id == currentUser.UserId).Select(user => user.IsGuest).SingleAsync(ct);
            if (isGuest || (await barriers.BlockedForAsync(currentUser.UserId, ct)).Contains(request.UserId))
            {
                throw AppException.NotFound("name_pronunciation_not_found");
            }
        }

        var key = await NamePronunciationRules.OnAsync(db, ct)
            ? await db.NamePronunciations.AsNoTracking().Where(item => item.UserId == request.UserId).Select(item => item.ObjectKey).FirstOrDefaultAsync(ct)
            : null;
        return key is null ? throw AppException.NotFound("name_pronunciation_not_found")
            : await objects.GetAsync(settings.FilesBucket, key, ct) ?? throw AppException.NotFound("name_pronunciation_not_found");
    }
}
