using System.Security.Cryptography;
using System.Text.Json;
using BlueChat.Application.Features.Chat;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Apps;

/// <summary>An incoming webhook as its owner sees it; <c>Url</c> only right after creating it (the secret is not kept).</summary>
public sealed record IncomingWebhookDto(Guid Id, string Name, Guid? ConversationId, Guid? TeamId, Guid? ChannelId, bool Enabled,
    DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, string? Url = null);

/// <summary>Creates a webhook into a chat (<c>ConversationId</c>) or a channel (<c>TeamId</c> + <c>ChannelId</c>) the caller may post in.</summary>
public sealed record CreateIncomingWebhook(string Name, Guid? ConversationId, Guid? TeamId, Guid? ChannelId) : IRequest<IncomingWebhookDto>;

/// <summary>My webhooks, optionally only those into one chat or channel.</summary>
public sealed record GetMyIncomingWebhooks(Guid? ConversationId = null, Guid? ChannelId = null) : IRequest<IReadOnlyList<IncomingWebhookDto>>;

public sealed record SetIncomingWebhookEnabled(Guid Id, bool Enabled) : IRequest<IncomingWebhookDto>;

public sealed record DeleteIncomingWebhook(Guid Id) : IRequest;

/// <summary>A post to a webhook's URL: the raw JSON body (at most <see cref="IncomingWebhookRules.MaxBodyBytes"/>).</summary>
public sealed record PostToIncomingWebhook(Guid Id, string Secret, JsonElement Body) : IRequest<Guid>;

public static class IncomingWebhookRules
{
    /// <summary>"The message size limit is 28 KB" (Microsoft Learn add-incoming-webhook, updated 2026-10-28, read 2026-12-06).</summary>
    public const int MaxBodyBytes = 28 * 1024;

    public const int MaxPerOwner = 50;

    public static byte[] Hash(string secret) => SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secret));
}

public sealed class CreateIncomingWebhookValidator : AbstractValidator<CreateIncomingWebhook>
{
    public CreateIncomingWebhookValidator()
    {
        RuleFor(r => r.Name).Must(n => n is not null && n.Trim().Length is > 0 and <= 80).WithErrorCode("webhook_name_invalid");
        RuleFor(r => r).Must(r => r.ConversationId is not null ^ (r.TeamId is not null && r.ChannelId is not null)).WithErrorCode("webhook_target_invalid");
    }
}

public sealed class CreateIncomingWebhookHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess channels, BlueChat.Infrastructure.Configuration.BcSettings settings,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies) : IRequestHandler<CreateIncomingWebhook, IncomingWebhookDto>
{
    public async Task<IncomingWebhookDto> Handle(CreateIncomingWebhook request, CancellationToken ct)
    {
        await AppAccess.RequireAsync(policies, currentUser, BlueChat.Infrastructure.Policies.BuiltInApps.IncomingWebhook, ct);
        await BlueChat.Application.Features.People.GuestRules.RequireMemberAsync(db, currentUser, ct);
        // The owner must be able to post there now; each post checks again as the owner.
        if (request.ConversationId is { } chat)
        {
            var member = await db.ConversationMembers.AnyAsync(m => m.ConversationId == chat && m.UserId == currentUser.UserId && m.LeftAt == null, ct)
                && await db.Conversations.AnyAsync(c => c.Id == chat && c.Type != ConversationType.ChannelThread, ct);
            if (!member)
            {
                throw AppException.NotFound("conversation_not_found");
            }
        }
        else
        {
            var (_, channel) = await channels.RequireChannelAsync(request.TeamId!.Value, request.ChannelId!.Value, write: true, ct);
            await channels.RequireMayWriteAsync(request.TeamId.Value, channel, reply: false, ct);
        }

        if (await db.IncomingWebhooks.CountAsync(w => w.OwnerId == currentUser.UserId, ct) >= IncomingWebhookRules.MaxPerOwner)
        {
            throw AppException.Conflict("webhook_limit");
        }

        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var hook = new IncomingWebhook
        {
            Name = request.Name.Trim(), OwnerId = currentUser.UserId, ConversationId = request.ConversationId, TeamId = request.TeamId,
            ChannelId = request.ChannelId, SecretHash = IncomingWebhookRules.Hash(secret),
        };
        db.IncomingWebhooks.Add(hook);
        await db.SaveChangesAsync(ct);
        // Under /api so the deployment's proxy already routes it to the API (same origin as the web app).
        return IncomingWebhookMapping.ToDto(hook) with { Url = $"{settings.WebUrl}/api/v1/hooks/{hook.Id:N}/{secret}" };
    }
}

internal static class IncomingWebhookMapping
{
    public static IncomingWebhookDto ToDto(IncomingWebhook w) =>
        new(w.Id, w.Name, w.ConversationId, w.TeamId, w.ChannelId, w.Enabled, w.CreatedAt, w.LastUsedAt);
}

public sealed class GetMyIncomingWebhooksHandler(BlueChatDbContext db, ICurrentUser currentUser)
    : IRequestHandler<GetMyIncomingWebhooks, IReadOnlyList<IncomingWebhookDto>>
{
    public async Task<IReadOnlyList<IncomingWebhookDto>> Handle(GetMyIncomingWebhooks request, CancellationToken ct) =>
        (await db.IncomingWebhooks.AsNoTracking().Where(w => w.OwnerId == currentUser.UserId
                && (request.ConversationId == null || w.ConversationId == request.ConversationId)
                && (request.ChannelId == null || w.ChannelId == request.ChannelId))
            .OrderByDescending(w => w.CreatedAt).ToListAsync(ct)).Select(IncomingWebhookMapping.ToDto).ToList();
}

public sealed class SetIncomingWebhookEnabledHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<SetIncomingWebhookEnabled, IncomingWebhookDto>
{
    public async Task<IncomingWebhookDto> Handle(SetIncomingWebhookEnabled request, CancellationToken ct)
    {
        var hook = await db.IncomingWebhooks.FirstOrDefaultAsync(w => w.Id == request.Id && w.OwnerId == currentUser.UserId, ct)
            ?? throw AppException.NotFound("webhook_not_found");
        hook.Enabled = request.Enabled;
        await db.SaveChangesAsync(ct);
        return IncomingWebhookMapping.ToDto(hook);
    }
}

public sealed class DeleteIncomingWebhookHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IRequestHandler<DeleteIncomingWebhook>
{
    public async Task Handle(DeleteIncomingWebhook request, CancellationToken ct)
    {
        var hook = await db.IncomingWebhooks.FirstOrDefaultAsync(w => w.Id == request.Id && w.OwnerId == currentUser.UserId, ct)
            ?? throw AppException.NotFound("webhook_not_found");
        hook.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// A post to a webhook (docs/00 D48): <c>{"text": "…"}</c>, or Teams' message envelope
/// <c>{"type":"message","attachments":[{"contentType":"application/vnd.microsoft.card.adaptive","content":{…}}]}</c> with one card, or a
/// MessageCard (T-731), on its own or in that envelope.
/// The message is sent as the webhook's owner (who must still be allowed to post there), marked "via" the webhook's name.
/// An unknown id, a wrong secret or a turned-off webhook all answer 404 alike.
/// </summary>
public sealed class PostToIncomingWebhookHandler(BlueChatDbContext db, JobIdentity identity, WebhookRateLimit limit, IMediator mediator, TimeProvider clock)
    : IRequestHandler<PostToIncomingWebhook, Guid>
{
    public async Task<Guid> Handle(PostToIncomingWebhook request, CancellationToken ct)
    {
        var hook = await db.IncomingWebhooks.IgnoreQueryFilters().FirstOrDefaultAsync(w => w.Id == request.Id && w.DeletedAt == null, ct);
        if (hook is null || !hook.Enabled || !CryptographicOperations.FixedTimeEquals(hook.SecretHash, IncomingWebhookRules.Hash(request.Secret)))
        {
            throw AppException.NotFound("webhook_not_found");
        }

        if (!await limit.TryTakeAsync(hook.Id))
        {
            throw new AppException(429, "rate_limited");
        }

        var (text, card) = Read(request.Body);
        if (await identity.ActAsAsync(hook.TenantId, hook.OwnerId, ct) != ResolveFailure.None)
        {
            throw AppException.Forbidden("webhook_owner_inactive");
        }

        var via = hook.Name;
        var body = card is null ? text : (text.Length > 0 ? text : card.Text.Length > 0 ? card.Text : via);
        Guid messageId;
        if (hook.ConversationId is { } chat)
        {
            messageId = (await mediator.Send(new SendMessage(chat, Guid.NewGuid(), body, MessageImportance.Normal, Card: card?.Json, Via: via), ct)).Id;
        }
        else
        {
            var post = await mediator.Send(new CreateChannelPost(hook.TeamId!.Value, hook.ChannelId!.Value, Guid.NewGuid(), null, body, null,
                Card: card?.Json, Via: via), ct);
            messageId = post.Post.Id;
        }

        await db.IncomingWebhooks.IgnoreQueryFilters().Where(w => w.Id == hook.Id)
            .ExecuteUpdateAsync(w => w.SetProperty(x => x.LastUsedAt, clock.GetUtcNow()), ct);
        return messageId;
    }

    private static (string Text, AdaptiveCards.Checked? Card) Read(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            throw AppException.BadRequest("webhook_payload_invalid");
        }

        // A MessageCard posted as the whole body (T-731): its text belongs to the card.
        if (MessageCards.IsMessageCard(body))
        {
            return ("", AdaptiveCards.Check(MessageCards.ToAdaptiveCard(body)));
        }

        var text = body.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()!.Trim() : "";
        if (text.Length > 20_000)
        {
            throw AppException.BadRequest("webhook_payload_invalid");
        }

        AdaptiveCards.Checked? card = null;
        if (body.TryGetProperty("attachments", out var attachments))
        {
            var cards = attachments.ValueKind == JsonValueKind.Array
                ? attachments.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.Object).ToList() : [];
            // One card per message: an Adaptive Card, or a MessageCard shown as one (T-731).
            if (cards.Count != 1 || !cards[0].TryGetProperty("contentType", out var type) || type.GetString() is not (AdaptiveCards.ContentType or MessageCards.ContentType)
                || !cards[0].TryGetProperty("content", out var content))
            {
                throw AppException.BadRequest("webhook_payload_invalid");
            }

            card = AdaptiveCards.Check(type.GetString() == MessageCards.ContentType ? MessageCards.ToAdaptiveCard(content) : content);
        }

        return text.Length == 0 && card is null ? throw AppException.BadRequest("webhook_payload_invalid") : (text, card);
    }
}
