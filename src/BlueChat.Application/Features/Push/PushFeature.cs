using System.Buffers.Text;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Push;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Push;

/// <summary>What a browser needs to subscribe: whether push is on and the VAPID public key (RFC 8292
/// "applicationServerKey").</summary>
public sealed record PushConfigDto(bool Enabled, string? PublicKey);

public sealed record GetPushConfig : IRequest<PushConfigDto>;

/// <summary>A browser's PushSubscription (endpoint and keys). The same endpoint again replaces its keys.</summary>
public sealed record SubscribePush(string Endpoint, string P256dh, string Auth) : IRequest;

public sealed record UnsubscribePush(string Endpoint) : IRequest;

public static class PushLimits
{
    /// <summary>One person's browsers; the oldest goes when a new one would pass this.</summary>
    public const int MaxSubscriptions = 20;
}

public sealed class SubscribePushValidator : AbstractValidator<SubscribePush>
{
    public SubscribePushValidator()
    {
        RuleFor(request => request.Endpoint).NotEmpty().MaximumLength(2048)
            .Must(endpoint => Uri.TryCreate(endpoint, UriKind.Absolute, out _)).WithErrorCode("push_subscription_invalid");
        RuleFor(request => request.P256dh).Must(key => Decodes(key, 65) is { } bytes && bytes[0] == 0x04).WithErrorCode("push_subscription_invalid");
        RuleFor(request => request.Auth).Must(key => Decodes(key, 16) is not null).WithErrorCode("push_subscription_invalid");
    }

    private static byte[]? Decodes(string? value, int length)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 128)
        {
            return null;
        }

        try
        {
            var bytes = Base64Url.DecodeFromChars(value);
            return bytes.Length == length ? bytes : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

public sealed class UnsubscribePushValidator : AbstractValidator<UnsubscribePush>
{
    public UnsubscribePushValidator() => RuleFor(request => request.Endpoint).NotEmpty().MaximumLength(2048);
}

public sealed class GetPushConfigHandler(BcSettings settings) : IRequestHandler<GetPushConfig, PushConfigDto>
{
    public Task<PushConfigDto> Handle(GetPushConfig request, CancellationToken ct)
    {
        if (settings.Push is not { } options)
        {
            return Task.FromResult(new PushConfigDto(false, null));
        }

        using var key = options.SigningKey();
        return Task.FromResult(new PushConfigDto(true, Base64Url.EncodeToString(WebPushCrypto.PublicKey(key))));
    }
}

public sealed class SubscribePushHandler(BlueChatDbContext db, ICurrentUser currentUser, BcSettings settings, TimeProvider clock) : IRequestHandler<SubscribePush>
{
    public async Task Handle(SubscribePush request, CancellationToken ct)
    {
        var options = settings.Push ?? throw AppException.BadRequest("push_disabled");
        // Only the push services browsers use: the server must never post to an address a client chose (SSRF).
        if (!options.Allows(new Uri(request.Endpoint)))
        {
            throw AppException.BadRequest("push_subscription_invalid");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.UserId, "push-subscribe", ct);
        // An endpoint belongs to one browser profile; whoever subscribes it last owns it.
        var existing = await db.PushSubscriptions.FirstOrDefaultAsync(item => item.Endpoint == request.Endpoint, ct);
        if (existing is not null)
        {
            existing.UserId = currentUser.UserId;
            existing.P256dh = request.P256dh;
            existing.Auth = request.Auth;
        }
        else
        {
            var mine = await db.PushSubscriptions.Where(item => item.UserId == currentUser.UserId).OrderBy(item => item.CreatedAt).ToListAsync(ct);
            foreach (var old in mine.Take(Math.Max(0, mine.Count - PushLimits.MaxSubscriptions + 1)))
            {
                old.DeletedAt = clock.GetUtcNow();
            }

            db.PushSubscriptions.Add(new PushSubscription { UserId = currentUser.UserId, Endpoint = request.Endpoint, P256dh = request.P256dh, Auth = request.Auth });
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}

public sealed class UnsubscribePushHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IRequestHandler<UnsubscribePush>
{
    public async Task Handle(UnsubscribePush request, CancellationToken ct)
    {
        await db.PushSubscriptions.Where(item => item.UserId == currentUser.UserId && item.Endpoint == request.Endpoint)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.DeletedAt, clock.GetUtcNow()), ct);
    }
}
