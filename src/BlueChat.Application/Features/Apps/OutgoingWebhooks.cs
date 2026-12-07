using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Application.Features.Apps;

/// <summary>An outgoing webhook of a team; <c>Key</c> (Base64, for checking the HMAC) only right after creating it.</summary>
public sealed record OutgoingWebhookDto(Guid Id, Guid TeamId, string Name, string? Description, string CallbackUrl, DateTimeOffset CreatedAt,
    string? Key = null);

/// <summary>A team owner adds a service called when someone @mentions <c>Name</c> in a standard channel of the team.</summary>
public sealed record CreateOutgoingWebhook(Guid TeamId, string Name, string? Description, string CallbackUrl) : IRequest<OutgoingWebhookDto>;

public sealed record GetOutgoingWebhooks(Guid TeamId) : IRequest<IReadOnlyList<OutgoingWebhookDto>>;

public sealed record DeleteOutgoingWebhook(Guid TeamId, Guid Id) : IRequest;

public static partial class OutgoingWebhookRules
{
    /// <summary>Letters, digits, spaces, "-" and "_", as people type it after "@".</summary>
    [GeneratedRegex(@"^[\p{L}\p{N}][\p{L}\p{N} _\-]{0,39}$")]
    public static partial Regex Name();

    /// <summary>"@Name" as a whole word (not followed by another letter, digit or "_"), ignoring case.</summary>
    public static bool Mentions(string text, string name) =>
        Regex.IsMatch(text, $@"(?<![\p{{L}}\p{{N}}_])@{Regex.Escape(name)}(?![\p{{L}}\p{{N}}_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}

public sealed class CreateOutgoingWebhookValidator : AbstractValidator<CreateOutgoingWebhook>
{
    public CreateOutgoingWebhookValidator(OutgoingWebhookOptions options)
    {
        RuleFor(r => r.Name).Must(n => n is not null && OutgoingWebhookRules.Name().IsMatch(n.Trim())).WithErrorCode("webhook_name_invalid");
        RuleFor(r => r.Description).MaximumLength(500);
        RuleFor(r => r.CallbackUrl).Must(u => u is not null && OutgoingWebhookSender.IsAcceptedUrl(u.Trim(), options.AllowHttp)).WithErrorCode("callback_url_invalid");
    }
}

public sealed class CreateOutgoingWebhookHandler(BlueChatDbContext db, TeamAccess teams, OutgoingWebhookKeys keys,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies, BlueChat.Infrastructure.Identity.ICurrentUser currentUser)
    : IRequestHandler<CreateOutgoingWebhook, OutgoingWebhookDto>
{
    public async Task<OutgoingWebhookDto> Handle(CreateOutgoingWebhook request, CancellationToken ct)
    {
        await AppAccess.RequireAsync(policies, currentUser, BlueChat.Infrastructure.Policies.BuiltInApps.OutgoingWebhook, ct);
        await teams.RequireOwnerAsync(request.TeamId, ct);
        var name = request.Name.Trim();
        if (await db.OutgoingWebhooks.AnyAsync(w => w.TeamId == request.TeamId && w.Name.ToLower() == name.ToLower(), ct))
        {
            throw AppException.Conflict("webhook_name_taken");
        }

        var (key, sealedKey) = keys.New();
        var hook = new OutgoingWebhook
        {
            TeamId = request.TeamId, Name = name, Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            CallbackUrl = request.CallbackUrl.Trim(), SealedKey = sealedKey,
        };
        db.OutgoingWebhooks.Add(hook);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error))
        {
            throw AppException.Conflict("webhook_name_taken");
        }

        return new OutgoingWebhookDto(hook.Id, hook.TeamId, hook.Name, hook.Description, hook.CallbackUrl, hook.CreatedAt, key);
    }
}

public sealed class GetOutgoingWebhooksHandler(BlueChatDbContext db, TeamAccess teams) : IRequestHandler<GetOutgoingWebhooks, IReadOnlyList<OutgoingWebhookDto>>
{
    public async Task<IReadOnlyList<OutgoingWebhookDto>> Handle(GetOutgoingWebhooks request, CancellationToken ct)
    {
        // Members see which outgoing webhooks they can @mention; where they call (a URL may hold a token) is for owners (BUG-079).
        var (_, member) = await teams.RequireMemberAsync(request.TeamId, ct);
        var owner = member.Role == TeamMemberRole.Owner;
        return await db.OutgoingWebhooks.AsNoTracking().Where(w => w.TeamId == request.TeamId).OrderBy(w => w.Name)
            .Select(w => new OutgoingWebhookDto(w.Id, w.TeamId, w.Name, w.Description, owner ? w.CallbackUrl : "", w.CreatedAt, null)).ToListAsync(ct);
    }
}

public sealed class DeleteOutgoingWebhookHandler(BlueChatDbContext db, TeamAccess teams, TimeProvider clock) : IRequestHandler<DeleteOutgoingWebhook>
{
    public async Task Handle(DeleteOutgoingWebhook request, CancellationToken ct)
    {
        await teams.RequireOwnerAsync(request.TeamId, ct);
        var hook = await db.OutgoingWebhooks.FirstOrDefaultAsync(w => w.Id == request.Id && w.TeamId == request.TeamId, ct)
            ?? throw AppException.NotFound("webhook_not_found");
        hook.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Wakes the dispatcher when a call is queued (it also looks every few seconds on its own).</summary>
public sealed class OutgoingWebhookSignal : IDisposable
{
    private readonly SemaphoreSlim _signal = new(0);

    public void Wake()
    {
        if (_signal.CurrentCount == 0)
        {
            _signal.Release();
        }
    }

    public Task WaitAsync(TimeSpan timeout, CancellationToken ct) => _signal.WaitAsync(timeout, ct);

    public void Dispose() => _signal.Dispose();
}

/// <summary>
/// After a post or reply in a standard channel: one call for each of the team's outgoing webhooks whose name it @mentions.
/// Messages that came through a webhook do not call webhooks (no loops). Private and shared channels do not either: "Users
/// can only message an Outgoing Webhook in public channels."
/// </summary>
public sealed class OutgoingWebhookTrigger(BlueChatDbContext db, OutgoingWebhookSignal signal)
{
    public async Task QueueAsync(Channel channel, Guid postId, Guid messageId, string text, string? via, CancellationToken ct)
    {
        if (via is not null || channel.Type != ChannelType.Standard || !text.Contains('@'))
        {
            return;
        }

        var hooks = await db.OutgoingWebhooks.AsNoTracking().Where(w => w.TeamId == channel.TeamId).Select(w => new { w.Id, w.Name }).ToListAsync(ct);
        var mentioned = hooks.Where(h => OutgoingWebhookRules.Mentions(text, h.Name)).ToList();
        if (mentioned.Count == 0)
        {
            return;
        }

        foreach (var hook in mentioned)
        {
            db.OutgoingWebhookCalls.Add(new OutgoingWebhookCall { WebhookId = hook.Id, MessageId = messageId, PostId = postId });
        }

        await db.SaveChangesAsync(ct);
        signal.Wake();
    }
}

/// <summary>
/// Sends one pending call (docs/00 D50): the activity JSON (open Bot Framework activity schema: type, id, timestamp, text,
/// from, conversation, recipient, channelData with team, channel and tenant) signed with the webhook's key; the answer
/// (<c>{"type":"message","text"}</c> or one Adaptive Card attachment) is posted in the same thread, as the webhook's creator
/// "via" its name. Sent once; a failure is kept with why.
/// </summary>
public sealed class OutgoingWebhookDispatch(BlueChatDbContext db, OutgoingWebhookSender sender, OutgoingWebhookKeys keys, JobIdentity identity,
    IMediator mediator, BcSettings settings, ILogger<OutgoingWebhookDispatch> log)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>False when nothing was pending.</summary>
    public async Task<bool> RunOneAsync(CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        OutgoingWebhookCall? call;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            call = await db.OutgoingWebhookCalls.FromSql($"""
                    SELECT c.* FROM chat.outgoing_webhook_calls c WHERE c.status = 'Pending' AND c.deleted_at IS NULL
                    ORDER BY c.created_at LIMIT 1 FOR UPDATE SKIP LOCKED
                    """).IgnoreQueryFilters().FirstOrDefaultAsync(ct);
            if (call is null)
            {
                return false;
            }

            // Claimed: sent once even if this node stops halfway.
            call.Status = OutgoingWebhookCallStatus.Failed;
            call.Error = "interrupted";
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        try
        {
            await DeliverAsync(call, ct);
            await SetAsync(call.Id, OutgoingWebhookCallStatus.Done, null);
        }
        catch (Exception error) when (error is InvalidOperationException or AppException or JsonException or FluentValidation.ValidationException)
        {
            log.LogInformation("Outgoing webhook call {Call} failed: {Error}", call.Id, error.Message);
            await SetAsync(call.Id, OutgoingWebhookCallStatus.Failed, error is AppException app ? app.Code : error.Message);
        }

        return true;
    }

    private Task SetAsync(Guid id, OutgoingWebhookCallStatus status, string? error) =>
        db.OutgoingWebhookCalls.IgnoreQueryFilters().Where(c => c.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, status).SetProperty(c => c.Error, error == null ? null : error.Length > 500 ? error[..500] : error));

    private async Task DeliverAsync(OutgoingWebhookCall call, CancellationToken ct)
    {
        var hook = await db.OutgoingWebhooks.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(w => w.Id == call.WebhookId && w.DeletedAt == null, ct)
            ?? throw new InvalidOperationException("webhook_deleted");
        var message = await db.Messages.IgnoreQueryFilters().AsNoTracking().FirstAsync(m => m.Id == call.MessageId, ct);
        var post = await db.Conversations.IgnoreQueryFilters().AsNoTracking().FirstAsync(c => c.Id == call.PostId, ct);
        var team = await db.Teams.IgnoreQueryFilters().AsNoTracking().FirstAsync(t => t.Id == hook.TeamId, ct);
        var channel = await db.Channels.IgnoreQueryFilters().AsNoTracking().FirstAsync(c => c.Id == post.ChannelId, ct);
        var author = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.Id == message.SenderId).Select(u => u.DisplayName).FirstOrDefaultAsync(ct);
        var activity = new
        {
            type = "message", id = message.Id.ToString("N"), timestamp = message.CreatedAt, serviceUrl = settings.WebUrl, channelId = "bluechat",
            from = new { id = message.SenderId.ToString("N"), name = author ?? "" },
            conversation = new { id = post.Id.ToString("N"), conversationType = "channel", isGroup = true, name = post.Title },
            recipient = new { id = hook.Id.ToString("N"), name = hook.Name },
            text = message.BodyText, textFormat = "plain",
            channelData = new
            {
                tenant = new { id = hook.TenantId.ToString("N") }, team = new { id = team.Id.ToString("N"), name = team.Name },
                channel = new { id = channel.Id.ToString("N"), name = channel.Name },
            },
        };
        var body = JsonSerializer.SerializeToUtf8Bytes(activity, Json);
        var answer = await sender.SendAsync(hook.CallbackUrl, keys.Open(hook.SealedKey), body, ct);
        var (text, card) = Read(answer);
        if (await identity.ActAsAsync(hook.TenantId, hook.CreatedBy ?? Guid.Empty, ct) != ResolveFailure.None)
        {
            throw new InvalidOperationException("webhook_owner_inactive");
        }

        await mediator.Send(new ReplyToChannelPost(team.Id, channel.Id, post.Id, Guid.NewGuid(), text.Length > 0 ? text : card?.Text is { Length: > 0 } t ? t : hook.Name,
            null, Card: card?.Json, Via: hook.Name, ByApp: true), ct);
    }

    /// <summary>The answer: a message with text, or with one Adaptive Card attachment.</summary>
    private static (string Text, AdaptiveCards.Checked? Card) Read(string answer)
    {
        using var doc = JsonDocument.Parse(answer);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("callback_answer_invalid");
        }

        var text = root.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()!.Trim() : "";
        AdaptiveCards.Checked? card = null;
        if (root.TryGetProperty("attachments", out var attachments) && attachments.ValueKind == JsonValueKind.Array)
        {
            var first = attachments.EnumerateArray().FirstOrDefault(a => a.ValueKind == JsonValueKind.Object
                && a.TryGetProperty("contentType", out var type) && type.GetString() == AdaptiveCards.ContentType);
            if (first.ValueKind == JsonValueKind.Object && first.TryGetProperty("content", out var content))
            {
                card = AdaptiveCards.Check(content);
            }
        }

        return text.Length == 0 && card is null ? throw new InvalidOperationException("callback_answer_invalid")
            : (text.Length > 20_000 ? text[..20_000] : text, card);
    }
}

/// <summary>Sends queued outgoing webhook calls as they come (woken by the trigger; looks every 5 seconds too).</summary>
public sealed class OutgoingWebhookWorker(IServiceScopeFactory scopes, OutgoingWebhookSignal signal, ILogger<OutgoingWebhookWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                bool more;
                do
                {
                    await using var scope = scopes.CreateAsyncScope();
                    more = await scope.ServiceProvider.GetRequiredService<OutgoingWebhookDispatch>().RunOneAsync(stoppingToken);
                }
                while (more);

                await signal.WaitAsync(TimeSpan.FromSeconds(5), stoppingToken);
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "Outgoing webhook pass failed");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }
}
