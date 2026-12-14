using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BlueChat.Application.Features.Chat;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Application.Features.Apps;

/// <summary>A bot as admins see it; <see cref="Key"/> only right after it was made or its key renewed (shown once).</summary>
public sealed record BotDto(Guid Id, string Name, string? Description, string BlueIdClientId, string Endpoint, bool Enabled, string? Key = null);

/// <summary>A bot people may chat with or owners may add to a team.</summary>
public sealed record BotInfo(Guid Id, string Name, string? Description);

public sealed record GetBots : IRequest<IReadOnlyList<BotDto>>;

public sealed record SaveBot(Guid? Id, string Name, string? Description, string BlueIdClientId, string Endpoint, bool Enabled) : IRequest<BotDto>;

public sealed record RenewBotKey(Guid Id) : IRequest<BotDto>;

public sealed record DeleteBot(Guid Id) : IRequest;

public sealed record GetAvailableBots : IRequest<IReadOnlyList<BotInfo>>;

/// <summary>Opens (installing it for the person if needed) the person's chat with a bot.</summary>
public sealed record OpenBotChat(Guid BotId) : IRequest<ConversationDto>;

public sealed record GetTeamBots(Guid TeamId) : IRequest<IReadOnlyList<BotInfo>>;

/// <summary>Installs for the caller the bots their app setup policy names (T-237) and they do not have yet; disabled or deleted bots
/// are left out. Run when the person opens BlueChat.</summary>
public sealed record InstallPolicyBots : IRequest;

public sealed record InstallTeamBot(Guid TeamId, Guid BotId) : IRequest<IReadOnlyList<BotInfo>>;

public sealed record UninstallTeamBot(Guid TeamId, Guid BotId) : IRequest;

/// <summary>Bots added to a group chat (T-212): any member adds or removes one; there it hears only @mentions, like in a channel.</summary>
public sealed record GetChatBots(Guid ConversationId) : IRequest<IReadOnlyList<BotInfo>>;

public sealed record InstallChatBot(Guid ConversationId, Guid BotId) : IRequest<IReadOnlyList<BotInfo>>;

public sealed record UninstallChatBot(Guid ConversationId, Guid BotId) : IRequest;

/// <summary>The Bot API: a message from the bot into a conversation it is installed in (its personal chat, or a channel post's thread).</summary>
public sealed record SendBotActivity(Guid ConversationId, string? Text, JsonElement? Card) : IRequest<MessageDto>;

public sealed record UpdateBotActivity(Guid ConversationId, Guid MessageId, string Text) : IRequest<MessageDto>;

public sealed record DeleteBotActivity(Guid ConversationId, Guid MessageId) : IRequest;

/// <summary>A proactive personal chat: only with someone who installed the bot ("the agent must be installed").</summary>
public sealed record CreateBotConversation(Guid UserId) : IRequest<Guid>;

/// <summary>A new post in a channel of a team the bot is installed in.</summary>
public sealed record PostBotChannelMessage(Guid TeamId, Guid ChannelId, string? Text, JsonElement? Card) : IRequest<ChannelPostDto>;

/// <summary>An activity feed notification from the bot (T-090). Microsoft Graph "Send activity feed notifications" (updated 2026-11-26,
/// read 2026-12-13): "The Teams app must be installed for the recipient, either personally or in a team or chat they're part of";
/// sendActivityNotification: "Microsoft Teams shows the first 150 characters" of the preview. Like its <c>systemDefault</c> type the
/// reason is free text (no declared activity types). Without <c>ConversationId</c> it is about the person's chat with the bot; with
/// one it is about that chat or channel post, which the bot must be in and the person must read.
/// Recipients as Graph has them: one person (<c>UserId</c>); up to 100 people at once (<c>UserIds</c>, sendActivityNotificationToRecipients
/// "up to 100 users at a time"), where those it cannot reach are left out; or everyone in the chat or channel (<c>AllMembers</c>,
/// chatMembersNotificationRecipient / channelMembersNotificationRecipient). <c>ChainId</c>: "Used to override a previous notification".</summary>
public sealed record SendBotNotification(Guid? UserId, Guid? ConversationId, string? Text, string? Preview, IReadOnlyList<Guid>? UserIds = null,
    bool AllMembers = false, long? ChainId = null) : IRequest;

public sealed class SendBotNotificationValidator : AbstractValidator<SendBotNotification>
{
    /// <summary>The reason fits the feed's detail column; the preview is cut to what Teams shows.</summary>
    public const int TextLength = 64;
    public const int PreviewLength = 150;
    public const int MaxRecipients = 100;

    public SendBotNotificationValidator()
    {
        RuleFor(r => r).Must(r => (r.UserId is not null ? 1 : 0) + (r.UserIds is not null ? 1 : 0) + (r.AllMembers ? 1 : 0) == 1
                && r.UserId != Guid.Empty && (!r.AllMembers || r.ConversationId is not null)
                && (r.UserIds is null || (r.UserIds.Count is > 0 and <= MaxRecipients && !r.UserIds.Contains(Guid.Empty))))
            .WithErrorCode("bot_recipients_invalid");
        RuleFor(r => r.Text).Must(t => t is not null && t.Trim().Length is > 0 and <= TextLength).WithErrorCode("bot_notification_text_invalid");
        RuleFor(r => r.Preview).Must(p => p is null || p.Length <= 4000).WithErrorCode("bot_notification_preview_too_long");
    }
}

public sealed class SaveBotValidator : AbstractValidator<SaveBot>
{
    public SaveBotValidator(OutgoingWebhookOptions options)
    {
        RuleFor(r => r.Name).Must(n => n is not null && OutgoingWebhookRules.Name().IsMatch(n.Trim())).WithErrorCode("bot_name_invalid");
        RuleFor(r => r.Description).MaximumLength(500);
        RuleFor(r => r.BlueIdClientId).Must(c => c is not null && Regex.IsMatch(c, "^[A-Za-z0-9._-]{1,100}$")).WithErrorCode("app_client_id_invalid");
        RuleFor(r => r.Endpoint).Must(u => u is not null && OutgoingWebhookSender.IsAcceptedUrl(u.Trim(), options.AllowHttp)).WithErrorCode("callback_url_invalid");
    }
}

internal static class BotRules
{
    public static BotDto Dto(Bot bot, string? key = null) => new(bot.Id, bot.Name, bot.Description, bot.BlueIdClientId, bot.Endpoint, bot.Enabled, key);

    public static async Task<Bot> EnabledAsync(BlueChatDbContext db, Guid id, CancellationToken ct) =>
        await db.Bots.FirstOrDefaultAsync(b => b.Id == id && b.Enabled, ct) ?? throw AppException.NotFound("bot_not_found");

    /// <summary>The installation update activity: "add" or "remove", personal or for a team.</summary>
    public static void QueueInstallation(BlueChatDbContext db, Bot bot, string action, Guid by, string byName, Guid? teamId, Guid? conversationId,
        string conversationType = "personal") =>
        db.BotActivities.Add(new BotActivity
        {
            BotId = bot.Id,
            Payload = JsonSerializer.Serialize(new
            {
                type = "installationUpdate", action, id = Guid.CreateVersion7().ToString("N"), timestamp = DateTimeOffset.UtcNow,
                from = new { id = by.ToString("N"), name = byName }, recipient = new { id = bot.Id.ToString("N"), name = bot.Name },
                conversation = conversationId is { } c ? new { id = c.ToString("N"), conversationType } : null,
                channelData = new { team = teamId is { } t ? new { id = t.ToString("N") } : null },
            }, JsonSerializerOptions.Web),
        });
}

public sealed class GetBotsHandler(BlueChatDbContext db) : IRequestHandler<GetBots, IReadOnlyList<BotDto>>
{
    public async Task<IReadOnlyList<BotDto>> Handle(GetBots request, CancellationToken ct) =>
        (await db.Bots.AsNoTracking().OrderBy(b => b.Name).ToListAsync(ct)).Select(b => BotRules.Dto(b)).ToList();
}

public sealed class SaveBotHandler(BlueChatDbContext db, ICurrentUser currentUser, OutgoingWebhookKeys keys, AuditWriter audit) : IRequestHandler<SaveBot, BotDto>
{
    public async Task<BotDto> Handle(SaveBot request, CancellationToken ct)
    {
        var name = request.Name.Trim();
        var client = request.BlueIdClientId.Trim();
        if (await db.Bots.AnyAsync(b => b.Id != request.Id && (b.Name == name || b.BlueIdClientId == client), ct))
        {
            throw AppException.Conflict("bot_name_taken");
        }

        string? key = null;
        Bot bot;
        if (request.Id is { } id)
        {
            bot = await db.Bots.FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw AppException.NotFound("bot_not_found");
        }
        else
        {
            var made = keys.New();
            key = made.Base64;
            var user = new UserCache { BlueIdUserId = "bot:" + Guid.CreateVersion7().ToString("N"), DisplayName = name };
            bot = new Bot { Name = name, BlueIdClientId = client, Endpoint = request.Endpoint.Trim(), SealedKey = made.Sealed, UserId = user.Id };
            user.BotId = bot.Id;
            db.Users.Add(user);
            db.Bots.Add(bot);
        }

        (bot.Name, bot.Description, bot.BlueIdClientId, bot.Endpoint, bot.Enabled) =
            (name, string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(), client, request.Endpoint.Trim(), request.Enabled);
        await db.Users.Where(u => u.Id == bot.UserId).ExecuteUpdateAsync(s => s.SetProperty(u => u.DisplayName, name), ct);
        await db.SaveChangesAsync(ct);
        var dto = BotRules.Dto(bot, key);
        await audit.WriteAsync(new AuditEntry(request.Id is null ? "bot.create" : "bot.update", AuditResult.Success, currentUser.TenantId, currentUser.UserId,
            Entity: "bot", EntityId: bot.Id.ToString(), NewValueJson: JsonSerializer.Serialize(dto with { Key = null })), ct);
        return dto;
    }
}

public sealed class RenewBotKeyHandler(BlueChatDbContext db, ICurrentUser currentUser, OutgoingWebhookKeys keys, AuditWriter audit) : IRequestHandler<RenewBotKey, BotDto>
{
    public async Task<BotDto> Handle(RenewBotKey request, CancellationToken ct)
    {
        var bot = await db.Bots.FirstOrDefaultAsync(b => b.Id == request.Id, ct) ?? throw AppException.NotFound("bot_not_found");
        var made = keys.New();
        bot.SealedKey = made.Sealed;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("bot.key", AuditResult.Success, currentUser.TenantId, currentUser.UserId, Entity: "bot", EntityId: bot.Id.ToString()), ct);
        return BotRules.Dto(bot, made.Base64);
    }
}

public sealed class DeleteBotHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit, TimeProvider clock) : IRequestHandler<DeleteBot>
{
    public async Task Handle(DeleteBot request, CancellationToken ct)
    {
        var bot = await db.Bots.FirstOrDefaultAsync(b => b.Id == request.Id, ct) ?? throw AppException.NotFound("bot_not_found");
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.BotInstallations.Where(i => i.BotId == bot.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.DeletedAt, now), ct);
        await db.Users.Where(u => u.Id == bot.UserId).ExecuteUpdateAsync(s => s.SetProperty(u => u.Status, UserStatus.Deleted), ct);
        bot.DeletedAt = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("bot.delete", AuditResult.Success, currentUser.TenantId, currentUser.UserId, Entity: "bot",
            EntityId: bot.Id.ToString(), OldValueJson: JsonSerializer.Serialize(BotRules.Dto(bot))), ct);
        await transaction.CommitAsync(ct);
    }
}

public sealed class GetAvailableBotsHandler(BlueChatDbContext db) : IRequestHandler<GetAvailableBots, IReadOnlyList<BotInfo>>
{
    public async Task<IReadOnlyList<BotInfo>> Handle(GetAvailableBots request, CancellationToken ct) =>
        await db.Bots.AsNoTracking().Where(b => b.Enabled).OrderBy(b => b.Name).Select(b => new BotInfo(b.Id, b.Name, b.Description)).ToListAsync(ct);
}

public sealed class OpenBotChatHandler(BlueChatDbContext db, ICurrentUser currentUser, IMediator mediator, BotActivitySignal signal)
    : IRequestHandler<OpenBotChat, ConversationDto>
{
    public async Task<ConversationDto> Handle(OpenBotChat request, CancellationToken ct)
    {
        var bot = await BotRules.EnabledAsync(db, request.BotId, ct);
        var chat = await mediator.Send(new GetOrCreateDirectConversation(bot.UserId), ct);
        if (!await db.BotInstallations.AnyAsync(i => i.BotId == bot.Id && i.UserId == currentUser.UserId, ct))
        {
            db.BotInstallations.Add(new BotInstallation { BotId = bot.Id, UserId = currentUser.UserId, ConversationId = chat.Id, InstalledBy = currentUser.UserId });
            BotRules.QueueInstallation(db, bot, "add", currentUser.UserId, currentUser.DisplayName, null, chat.Id);
            await db.SaveChangesAsync(ct);
            signal.Wake();
        }

        return chat;
    }
}

public sealed class InstallPolicyBotsHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies, IMediator mediator)
    : IRequestHandler<InstallPolicyBots>
{
    public async Task Handle(InstallPolicyBots request, CancellationToken ct)
    {
        var named = (await policies.AppSetupAsync(currentUser.UserId, ct)).InstalledBots;
        if (named.Count == 0)
        {
            return;
        }

        var missing = await db.Bots.AsNoTracking().Where(b => named.Contains(b.Id) && b.Enabled)
            .Where(b => !db.BotInstallations.Any(i => i.BotId == b.Id && i.UserId == currentUser.UserId))
            .OrderBy(b => b.Name).Select(b => b.Id).ToListAsync(ct);
        foreach (var botId in missing)
        {
            try
            {
                await mediator.Send(new OpenBotChat(botId), ct);
            }
            catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error))
            {
                // Another request of the same person installed it at the same moment.
                db.ChangeTracker.Clear();
            }
        }
    }
}

public sealed class GetTeamBotsHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetTeamBots, IReadOnlyList<BotInfo>>
{
    public async Task<IReadOnlyList<BotInfo>> Handle(GetTeamBots request, CancellationToken ct)
    {
        if (!await db.TeamMembers.AnyAsync(m => m.TeamId == request.TeamId && m.UserId == currentUser.UserId, ct))
        {
            throw AppException.NotFound("team_not_found");
        }

        return await (from i in db.BotInstallations join b in db.Bots on i.BotId equals b.Id
                      where i.TeamId == request.TeamId && b.Enabled
                      orderby b.Name select new BotInfo(b.Id, b.Name, b.Description)).ToListAsync(ct);
    }
}

/// <summary>Who adds and removes a team's apps: owners always, members while the team allows it (<see cref="TeamSettings.MembersCanAddRemoveApps"/>),
/// guests never.</summary>
internal static class TeamApps
{
    public static async Task RequireRightAsync(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, Guid teamId, CancellationToken ct)
    {
        var team = await db.Teams.AsNoTracking().FirstOrDefaultAsync(t => t.Id == teamId, ct);
        if (team is null || !await db.TeamMembers.AnyAsync(m => m.TeamId == teamId && m.UserId == currentUser.UserId, ct))
        {
            throw AppException.NotFound("team_not_found");
        }

        var role = await access.RoleInTeamAsync(teamId, ct);
        if (role != TeamMemberRole.Owner && !(role == TeamMemberRole.Member && TeamSettings.Parse(team.Settings).MembersCanAddRemoveApps))
        {
            throw AppException.Forbidden("team_permission_denied");
        }
    }
}

public sealed class InstallTeamBotHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, IMediator mediator, BotActivitySignal signal)
    : IRequestHandler<InstallTeamBot, IReadOnlyList<BotInfo>>
{
    public async Task<IReadOnlyList<BotInfo>> Handle(InstallTeamBot request, CancellationToken ct)
    {
        await TeamApps.RequireRightAsync(db, currentUser, access, request.TeamId, ct);
        var bot = await BotRules.EnabledAsync(db, request.BotId, ct);
        if (!await db.BotInstallations.AnyAsync(i => i.BotId == bot.Id && i.TeamId == request.TeamId, ct))
        {
            db.BotInstallations.Add(new BotInstallation { BotId = bot.Id, TeamId = request.TeamId, InstalledBy = currentUser.UserId });
            BotRules.QueueInstallation(db, bot, "add", currentUser.UserId, currentUser.DisplayName, request.TeamId, null);
            await db.SaveChangesAsync(ct);
            signal.Wake();
        }

        return await mediator.Send(new GetTeamBots(request.TeamId), ct);
    }
}

public sealed class UninstallTeamBotHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, BotActivitySignal signal, TimeProvider clock)
    : IRequestHandler<UninstallTeamBot>
{
    public async Task Handle(UninstallTeamBot request, CancellationToken ct)
    {
        await TeamApps.RequireRightAsync(db, currentUser, access, request.TeamId, ct);
        var installation = await db.BotInstallations.FirstOrDefaultAsync(i => i.BotId == request.BotId && i.TeamId == request.TeamId, ct)
            ?? throw AppException.NotFound("bot_not_found");
        installation.DeletedAt = clock.GetUtcNow();
        if (await db.Bots.FirstOrDefaultAsync(b => b.Id == request.BotId, ct) is { } bot)
        {
            BotRules.QueueInstallation(db, bot, "remove", currentUser.UserId, currentUser.DisplayName, request.TeamId, null);
        }

        await db.SaveChangesAsync(ct);
        signal.Wake();
    }
}

public sealed class GetChatBotsHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetChatBots, IReadOnlyList<BotInfo>>
{
    public async Task<IReadOnlyList<BotInfo>> Handle(GetChatBots request, CancellationToken ct)
    {
        await ChatBots.RequireGroupMemberAsync(db, currentUser, request.ConversationId, ct);
        return await ChatBots.ListAsync(db, request.ConversationId, ct);
    }
}

public sealed class InstallChatBotHandler(BlueChatDbContext db, ICurrentUser currentUser, BotActivitySignal signal)
    : IRequestHandler<InstallChatBot, IReadOnlyList<BotInfo>>
{
    public async Task<IReadOnlyList<BotInfo>> Handle(InstallChatBot request, CancellationToken ct)
    {
        await ChatBots.RequireGroupMemberAsync(db, currentUser, request.ConversationId, ct);
        var bot = await BotRules.EnabledAsync(db, request.BotId, ct);
        if (!await db.BotInstallations.AnyAsync(i => i.BotId == bot.Id && i.ConversationId == request.ConversationId && i.UserId == null, ct))
        {
            db.BotInstallations.Add(new BotInstallation { BotId = bot.Id, ConversationId = request.ConversationId, InstalledBy = currentUser.UserId });
            BotRules.QueueInstallation(db, bot, "add", currentUser.UserId, currentUser.DisplayName, null, request.ConversationId, "groupChat");
            await db.SaveChangesAsync(ct);
            signal.Wake();
        }

        return await ChatBots.ListAsync(db, request.ConversationId, ct);
    }
}

public sealed class UninstallChatBotHandler(BlueChatDbContext db, ICurrentUser currentUser, BotActivitySignal signal, TimeProvider clock)
    : IRequestHandler<UninstallChatBot>
{
    public async Task Handle(UninstallChatBot request, CancellationToken ct)
    {
        await ChatBots.RequireGroupMemberAsync(db, currentUser, request.ConversationId, ct);
        var installation = await db.BotInstallations.FirstOrDefaultAsync(i => i.BotId == request.BotId && i.ConversationId == request.ConversationId
            && i.UserId == null, ct) ?? throw AppException.NotFound("bot_not_found");
        installation.DeletedAt = clock.GetUtcNow();
        if (await db.Bots.FirstOrDefaultAsync(b => b.Id == request.BotId, ct) is { } bot)
        {
            BotRules.QueueInstallation(db, bot, "remove", currentUser.UserId, currentUser.DisplayName, null, request.ConversationId, "groupChat");
        }

        await db.SaveChangesAsync(ct);
        signal.Wake();
    }
}

internal static class ChatBots
{
    public static async Task RequireGroupMemberAsync(BlueChatDbContext db, ICurrentUser currentUser, Guid conversationId, CancellationToken ct)
    {
        var type = await (from c in db.Conversations
                          join m in db.ConversationMembers on c.Id equals m.ConversationId
                          where c.Id == conversationId && m.UserId == currentUser.UserId && m.LeftAt == null
                          select (ConversationType?)c.Type).FirstOrDefaultAsync(ct) ?? throw AppException.NotFound("conversation_not_found");
        if (type != ConversationType.Group)
        {
            throw AppException.BadRequest("group_chat_only");
        }
    }

    public static async Task<IReadOnlyList<BotInfo>> ListAsync(BlueChatDbContext db, Guid conversationId, CancellationToken ct) =>
        await (from i in db.BotInstallations join b in db.Bots on i.BotId equals b.Id
               where i.ConversationId == conversationId && i.UserId == null && b.Enabled
               orderby b.Name select new BotInfo(b.Id, b.Name, b.Description)).ToListAsync(ct);
}

/// <summary>Wakes the bot dispatcher when an activity is queued (it also looks every 5 seconds on its own).</summary>
public sealed class BotActivitySignal : IDisposable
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
/// What a bot hears (D91): every message someone sends in their personal chat with it, and, in a team it is installed in, posts and replies
/// that @mention it ("agents in group chats and channels only receive messages when they're directly @mentioned"). Its own messages, and
/// those that came through a webhook or another bot, are not sent back to it.
/// </summary>
public sealed class BotMessageListener(BlueChatDbContext db, BotActivitySignal signal) : IMessageChangeListener
{
    public async Task ChangedAsync(StoredMessage message, string changeType, CancellationToken ct)
    {
        if (changeType != "created" || message.Kind != MessageKind.Text || message.Via is not null)
        {
            return;
        }

        var place = await db.Conversations.AsNoTracking().Where(c => c.Id == message.ConversationId)
            .Select(c => new { c.Type, c.DirectUserOneId, c.DirectUserTwoId, c.TeamId, c.ChannelId }).SingleOrDefaultAsync(ct);
        if (place is null)
        {
            return;
        }

        var sender = await db.Users.AsNoTracking().Where(u => u.Id == message.SenderId).Select(u => new { u.DisplayName, u.BotId }).FirstOrDefaultAsync(ct);
        if (sender is null || sender.BotId is not null)
        {
            return;
        }

        List<Bot> bots;
        object conversation;
        object? channelData = null;
        if (place.Type == ConversationType.OneOnOne)
        {
            bots = await (from u in db.Users join b in db.Bots on u.BotId equals b.Id
                          where (u.Id == place.DirectUserOneId || u.Id == place.DirectUserTwoId) && b.Enabled select b).ToListAsync(ct);
            conversation = new { id = message.ConversationId.ToString("N"), conversationType = "personal" };
        }
        else if (place.Type == ConversationType.Group)
        {
            bots = (await (from i in db.BotInstallations join b in db.Bots on i.BotId equals b.Id
                           where i.ConversationId == message.ConversationId && i.UserId == null && b.Enabled select b).ToListAsync(ct))
                .Where(b => OutgoingWebhookRules.Mentions(message.BodyText, b.Name)).ToList();
            conversation = new { id = message.ConversationId.ToString("N"), conversationType = "groupChat" };
        }
        else if (place.Type == ConversationType.ChannelThread && place.TeamId is { } team)
        {
            bots = (await (from i in db.BotInstallations join b in db.Bots on i.BotId equals b.Id where i.TeamId == team && b.Enabled select b).ToListAsync(ct))
                .Where(b => OutgoingWebhookRules.Mentions(message.BodyText, b.Name)).ToList();
            conversation = new { id = message.ConversationId.ToString("N"), conversationType = "channel" };
            channelData = new { team = new { id = team.ToString("N") }, channel = new { id = place.ChannelId?.ToString("N") } };
        }
        else
        {
            return;
        }

        foreach (var bot in bots)
        {
            db.BotActivities.Add(new BotActivity
            {
                BotId = bot.Id,
                Payload = JsonSerializer.Serialize(new
                {
                    type = "message", id = message.Id.ToString("N"), timestamp = message.SentAt, text = message.BodyText, textFormat = "plain",
                    from = new { id = message.SenderId.ToString("N"), name = sender.DisplayName }, recipient = new { id = bot.Id.ToString("N"), name = bot.Name },
                    conversation, channelData,
                }, JsonSerializerOptions.Web),
            });
        }

        if (bots.Count > 0)
        {
            await db.SaveChangesAsync(ct);
            signal.Wake();
        }
    }
}

/// <summary>Sends one queued activity to its bot, signed like an outgoing webhook (<c>Authorization: HMAC …</c>); sent once.</summary>
public sealed class BotActivityDispatch(BlueChatDbContext db, OutgoingWebhookSender sender, OutgoingWebhookKeys keys, ILogger<BotActivityDispatch> log)
{
    public async Task<bool> RunOneAsync(CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        BotActivity? item;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            item = await db.BotActivities.FromSql($"""
                    SELECT a.* FROM chat.bot_activities a WHERE a.done = false AND a.deleted_at IS NULL ORDER BY a.created_at LIMIT 1 FOR UPDATE SKIP LOCKED
                    """).IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(ct);
            if (item is null)
            {
                return false;
            }

            await db.BotActivities.IgnoreQueryFilters().Where(a => a.Id == item.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.Done, true).SetProperty(a => a.Error, "interrupted"), ct);
            await transaction.CommitAsync(ct);
        }

        string? error = null;
        try
        {
            var bot = await db.Bots.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(b => b.Id == item.BotId && b.DeletedAt == null && b.Enabled, ct)
                ?? throw new InvalidOperationException("bot_off");
            var tenant = await db.Tenants.IgnoreQueryFilters().AsNoTracking().Where(t => t.Id == item.TenantId).Select(t => t.BlueIdTenantId).SingleAsync(ct);
            // The organisation is stamped here, as Bot Framework's channelData.tenant.
            var activity = System.Text.Json.Nodes.JsonNode.Parse(item.Payload)!.AsObject();
            activity["serviceUrl"] = "bluechat";
            activity["channelId"] = "bluechat";
            var channelData = activity["channelData"] as System.Text.Json.Nodes.JsonObject ?? [];
            channelData["tenant"] = new System.Text.Json.Nodes.JsonObject { ["id"] = tenant };
            activity["channelData"] = channelData;
            var body = JsonSerializer.SerializeToUtf8Bytes(activity);
            await sender.SendAsync(bot.Endpoint, keys.Open(bot.SealedKey), body, ct);
        }
        catch (InvalidOperationException failure)
        {
            error = failure.Message;
            log.LogInformation("Bot activity {Item} failed: {Error}", item.Id, error);
        }

        await db.BotActivities.IgnoreQueryFilters().Where(a => a.Id == item.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.Error, error), ct);
        return true;
    }
}

public sealed class BotActivityWorker(IServiceScopeFactory scopes, BotActivitySignal signal, ILogger<BotActivityWorker> log) : BackgroundService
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
                    more = await scope.ServiceProvider.GetRequiredService<BotActivityDispatch>().RunOneAsync(stoppingToken);
                }
                while (more);

                await signal.WaitAsync(TimeSpan.FromSeconds(5), stoppingToken);
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "Bot activity pass failed");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }
}

/// <summary>
/// Where the calling bot may write (D91): its personal chats (as itself), or a channel post's thread in a team it is installed in — posted by
/// the owner who installed it, "via" the bot, as outgoing webhooks' answers are.
/// </summary>
public sealed class BotPlaces(BlueChatDbContext db, BotCaller bot, JobIdentity identity)
{
    /// <summary><c>ViaInstaller</c>: a group chat, where the bot writes as the member who added it, with its name (like a channel).</summary>
    public sealed record Place(Guid ConversationId, Guid? TeamId, Guid? ChannelId, bool ViaInstaller = false);

    public async Task<Place> RequireAsync(Guid conversationId, CancellationToken ct)
    {
        var chat = await db.Conversations.AsNoTracking().Where(c => c.Id == conversationId)
            .Select(c => new { c.Type, c.DirectUserOneId, c.DirectUserTwoId, c.TeamId, c.ChannelId }).FirstOrDefaultAsync(ct)
            ?? throw AppException.NotFound("conversation_not_found");
        if (chat.Type == ConversationType.OneOnOne && (chat.DirectUserOneId == bot.BotUserId || chat.DirectUserTwoId == bot.BotUserId)
            && await db.BotInstallations.AnyAsync(i => i.BotId == bot.BotId && i.ConversationId == conversationId, ct))
        {
            return new Place(conversationId, null, null);
        }

        if (chat.Type == ConversationType.ChannelThread && chat.TeamId is { } team)
        {
            await ActAsInstallerAsync(team, ct);
            return new Place(conversationId, team, chat.ChannelId);
        }

        if (chat.Type == ConversationType.Group
            && await db.BotInstallations.AsNoTracking().FirstOrDefaultAsync(i => i.BotId == bot.BotId && i.ConversationId == conversationId && i.UserId == null, ct)
                is { } installed)
        {
            // The member who added it must still be in the chat (the message store checks that as them).
            if (await identity.ActAsAsync(installed.TenantId, installed.InstalledBy, ct) != ResolveFailure.None)
            {
                throw AppException.Forbidden("bot_not_installed");
            }

            return new Place(conversationId, null, null, ViaInstaller: true);
        }

        throw AppException.Forbidden("bot_not_installed");
    }

    public async Task ActAsInstallerAsync(Guid teamId, CancellationToken ct)
    {
        var installation = await db.BotInstallations.AsNoTracking().FirstOrDefaultAsync(i => i.BotId == bot.BotId && i.TeamId == teamId, ct)
            ?? throw AppException.Forbidden("bot_not_installed");
        if (await identity.ActAsAsync(installation.TenantId, installation.InstalledBy, ct) != ResolveFailure.None)
        {
            throw AppException.Forbidden("bot_not_installed");
        }
    }

    public static string? Card(JsonElement? card) => card is { ValueKind: JsonValueKind.Object } c ? AdaptiveCards.Check(c, fromBot: true).Json : null;
}

public sealed class SendBotActivityHandler(BotPlaces places, BotCaller bot, IMediator mediator) : IRequestHandler<SendBotActivity, MessageDto>
{
    public async Task<MessageDto> Handle(SendBotActivity request, CancellationToken ct)
    {
        var text = request.Text?.Trim() ?? "";
        if (text.Length == 0 && request.Card is null)
        {
            throw AppException.BadRequest("bot_message_empty");
        }

        var card = BotPlaces.Card(request.Card);
        var place = await places.RequireAsync(request.ConversationId, ct);
        return place.TeamId is { } team
            ? await mediator.Send(new ReplyToChannelPost(team, place.ChannelId!.Value, place.ConversationId, Guid.NewGuid(), text.Length > 0 ? text : bot.Name, null,
                Card: card, Via: bot.Name, ByApp: true), ct)
            : await mediator.Send(new SendMessage(place.ConversationId, Guid.NewGuid(), text.Length > 0 ? text : bot.Name, MessageImportance.Normal, Card: card,
                Via: place.ViaInstaller ? bot.Name : null, ByApp: place.ViaInstaller), ct);
    }
}

public sealed class UpdateBotActivityHandler(BotPlaces places, IMediator mediator) : IRequestHandler<UpdateBotActivity, MessageDto>
{
    public async Task<MessageDto> Handle(UpdateBotActivity request, CancellationToken ct)
    {
        var place = await places.RequireAsync(request.ConversationId, ct);
        // "An agent can't update or delete messages sent by the user": only the bot's own (AppMessages); in a channel through the channel's
        // rules (BUG-139: the chat path does not serve a channel's conversations).
        return place.TeamId is { } team
            ? await mediator.Send(new EditChannelMessage(team, place.ChannelId!.Value, place.ConversationId, request.MessageId, request.Text, null), ct)
            : await mediator.Send(new EditMessage(request.ConversationId, request.MessageId, request.Text), ct);
    }
}

public sealed class DeleteBotActivityHandler(BotPlaces places, IMediator mediator) : IRequestHandler<DeleteBotActivity>
{
    public async Task Handle(DeleteBotActivity request, CancellationToken ct)
    {
        var place = await places.RequireAsync(request.ConversationId, ct);
        if (place.TeamId is { } team)
        {
            await mediator.Send(new SetChannelMessageDeleted(team, place.ChannelId!.Value, place.ConversationId, request.MessageId, true), ct);
        }
        else
        {
            await mediator.Send(new SetMessageDeleted(request.ConversationId, request.MessageId, true), ct);
        }
    }
}

public sealed class CreateBotConversationHandler(BlueChatDbContext db, BotCaller bot) : IRequestHandler<CreateBotConversation, Guid>
{
    public async Task<Guid> Handle(CreateBotConversation request, CancellationToken ct) =>
        await db.BotInstallations.AsNoTracking().Where(i => i.BotId == bot.BotId && i.UserId == request.UserId && i.ConversationId != null)
            .Select(i => i.ConversationId!.Value).FirstOrDefaultAsync(ct) is { } id && id != Guid.Empty
            ? id : throw AppException.Forbidden("bot_not_installed");
}

public sealed class PostBotChannelMessageHandler(BotPlaces places, BotCaller bot, IMediator mediator) : IRequestHandler<PostBotChannelMessage, ChannelPostDto>
{
    public async Task<ChannelPostDto> Handle(PostBotChannelMessage request, CancellationToken ct)
    {
        var text = request.Text?.Trim() ?? "";
        if (text.Length == 0 && request.Card is null)
        {
            throw AppException.BadRequest("bot_message_empty");
        }

        var card = BotPlaces.Card(request.Card);
        await places.ActAsInstallerAsync(request.TeamId, ct);
        return await mediator.Send(new CreateChannelPost(request.TeamId, request.ChannelId, Guid.NewGuid(), null, text.Length > 0 ? text : bot.Name, null,
            Card: card, Via: bot.Name, ByApp: true), ct);
    }
}

public sealed class SendBotNotificationHandler(BlueChatDbContext db, BotCaller bot, BotPlaces places, BlueChat.Infrastructure.Activity.ActivityFeed activity,
    TimeProvider clock)
    : IRequestHandler<SendBotNotification>
{
    public async Task Handle(SendBotNotification request, CancellationToken ct)
    {
        Guid? place = null, teamId = null, channelId = null;
        Channel? channel = null;
        if (request.ConversationId is { } about)
        {
            var found = await places.RequireAsync(about, ct);
            (place, teamId, channelId) = (found.ConversationId, found.TeamId, found.ChannelId);
            channel = channelId is { } inChannel ? await db.Channels.AsNoTracking().FirstOrDefaultAsync(c => c.Id == inChannel, ct) : null;
        }

        // One person must be reachable; of several, those who are not are left out.
        var one = request.UserId is not null;
        var recipients = request.AllMembers
            ? channel is not null
                ? await ChannelReaders.UserIds(db, channel).Distinct().ToListAsync(ct)
                : await db.ConversationMembers.AsNoTracking().Where(m => m.ConversationId == place && m.LeftAt == null).Select(m => m.UserId).ToListAsync(ct)
            : request.UserIds?.Distinct().ToList() ?? [request.UserId!.Value];
        recipients.Remove(bot.BotUserId);
        if (recipients.Count == 0)
        {
            throw AppException.BadRequest("bot_recipients_invalid");
        }
        var targets = new List<(Guid User, Guid Conversation)>();
        if (place is { } at)
        {
            var readers = request.AllMembers ? recipients.ToHashSet()
                : channel is not null ? (await ChannelReaders.UserIds(db, channel).Where(id => recipients.Contains(id)).ToListAsync(ct)).ToHashSet()
                : (await db.ConversationMembers.AsNoTracking().Where(m => m.ConversationId == at && m.LeftAt == null && recipients.Contains(m.UserId))
                    .Select(m => m.UserId).ToListAsync(ct)).ToHashSet();
            if (one && !readers.Contains(recipients[0]))
            {
                throw AppException.Forbidden("bot_recipient_not_here");
            }

            targets.AddRange(recipients.Where(readers.Contains).Select(user => (user, at)));
        }
        else
        {
            var personal = await db.BotInstallations.AsNoTracking()
                .Where(i => i.BotId == bot.BotId && i.UserId != null && recipients.Contains(i.UserId.Value) && i.ConversationId != null)
                .Select(i => new { User = i.UserId!.Value, Chat = i.ConversationId!.Value }).ToListAsync(ct);
            if (one && personal.Count == 0)
            {
                throw AppException.Forbidden("bot_not_installed");
            }

            targets.AddRange(personal.DistinctBy(p => p.User).Select(p => (p.User, p.Chat)));
        }

        // Turned off by the person (Settings, T-090): nothing reaches their feed. The bot hears success either way.
        var users = targets.Select(t => t.User).ToList();
        var settings = await db.UserSettings.AsNoTracking().Where(s => users.Contains(s.UserId)).Select(s => new { s.UserId, s.Settings }).ToListAsync(ct);
        var chosen = settings.Select(s => (s.UserId, Dto: JsonSerializer.Deserialize<Me.UserSettingsDto>(s.Settings, Me.UserSettingsDto.Json)!)).ToList();
        var muted = chosen.Where(s => s.Dto.MutedApps.Contains(bot.BotId)).Select(s => s.UserId).ToHashSet();
        // "Only in Activity" (T-575): in the feed without a banner.
        var feedOnly = chosen.Where(s => s.Dto.FeedOnlyApps.Contains(bot.BotId)).Select(s => s.UserId).ToHashSet();
        targets.RemoveAll(t => muted.Contains(t.User));
        if (targets.Count == 0)
        {
            return;
        }

        var preview = request.Preview?.Trim() is { Length: > 0 } text
            ? text.Length > SendBotNotificationValidator.PreviewLength ? text[..(SendBotNotificationValidator.PreviewLength - 1)] + "…" : text
            : null;
        if (request.ChainId is { } chain)
        {
            // The same chain from this app replaces what it said before.
            var told = targets.Select(t => t.User).ToList();
            var now = clock.GetUtcNow();
            // Tracked, so the old items go only together with the new ones in the one save below.
            foreach (var earlier in await db.ActivityItems.Where(item => item.Kind == ActivityKind.AppNotification && item.ActorId == bot.BotUserId
                         && item.ChainId == chain && told.Contains(item.UserId)).ToListAsync(ct))
            {
                earlier.DeletedAt = now;
            }
        }

        foreach (var (user, conversation) in targets)
        {
            activity.AppNotification(user, bot.BotUserId, conversation, teamId, channelId, request.Text!.Trim(), preview, request.ChainId,
                banner: !feedOnly.Contains(user));
        }

        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);
    }
}

/// <summary>
/// Someone used an Action.Execute or Action.Submit on a bot's card (T-212). Microsoft Learn "Card actions" (updated 2026-12-04, read
/// 2026-12-08): "Universal Action submissions are delivered to your bot as invoke activities named adaptiveCard/action" with "the input
/// values merged with the action data"; Action.Submit ("Legacy action type") arrives as a message activity whose <c>value</c> is that data.
/// BlueChat queues the activity like any other (D91, delivered once); the bot answers by posting or updating its message.
/// </summary>
public sealed record SubmitCardAction(Guid ConversationId, Guid MessageId, string Type, string? Verb, JsonElement? Data,
    IReadOnlyDictionary<string, string>? Inputs) : IRequest;

public sealed class SubmitCardActionValidator : AbstractValidator<SubmitCardAction>
{
    public SubmitCardActionValidator()
    {
        RuleFor(r => r.Type).Must(t => t is "Action.Execute" or "Action.Submit").WithErrorCode("card_action_invalid");
        RuleFor(r => r.Verb).MaximumLength(100).WithErrorCode("card_action_invalid");
        RuleFor(r => r.Data).Must(d => d is null || d.Value.GetRawText().Length <= AdaptiveCards.MaxData).WithErrorCode("card_action_invalid");
        RuleFor(r => r.Inputs).Must(i => i is null || i.Count <= 50 && i.All(p => p.Key.Length is > 0 and <= 100 && p.Value.Length <= 5000))
            .WithErrorCode("card_action_invalid");
    }
}

public sealed class SubmitCardActionHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess channels, BotActivitySignal signal,
    TimeProvider clock) : IRequestHandler<SubmitCardAction>
{
    public async Task Handle(SubmitCardAction request, CancellationToken ct)
    {
        var place = await db.Conversations.AsNoTracking().Where(c => c.Id == request.ConversationId)
            .Select(c => new { c.Type, c.TeamId, c.ChannelId }).FirstOrDefaultAsync(ct) ?? throw AppException.NotFound("conversation_not_found");
        var inChannel = place is { Type: ConversationType.ChannelThread, TeamId: not null, ChannelId: not null };
        if (inChannel)
        {
            await channels.RequireChannelAsync(place.TeamId!.Value, place.ChannelId!.Value, write: false, ct);
            await channels.RequirePostAsync(place.TeamId.Value, place.ChannelId.Value, request.ConversationId, ct);
        }
        else if (!await db.ConversationMembers.AnyAsync(m => m.ConversationId == request.ConversationId && m.UserId == currentUser.UserId && m.LeftAt == null, ct))
        {
            throw AppException.NotFound("conversation_not_found");
        }

        var message = await db.Messages.AsNoTracking()
            .Where(m => m.Id == request.MessageId && m.ConversationId == request.ConversationId && m.DeletedAt == null && m.Card != null)
            .Select(m => new { m.SenderId, m.Via, m.ByApp }).FirstOrDefaultAsync(ct) ?? throw AppException.NotFound("message_not_found");
        // The bot that wrote the card: its own user in a personal chat, or (in a channel) the bot of that name installed in the team.
        var botId = await db.Users.AsNoTracking().Where(u => u.Id == message.SenderId).Select(u => u.BotId).FirstOrDefaultAsync(ct);
        if (botId is null && message.ByApp && message.Via is { } name)
        {
            botId = await (from i in db.BotInstallations join b in db.Bots on i.BotId equals b.Id
                           where (inChannel ? i.TeamId == place.TeamId : i.ConversationId == request.ConversationId && i.UserId == null) && b.Name == name
                           select (Guid?)b.Id).FirstOrDefaultAsync(ct);
        }

        var bot = botId is { } id ? await db.Bots.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id && b.Enabled, ct) : null;
        if (bot is null)
        {
            throw AppException.BadRequest("card_action_unsupported");
        }

        // The inputs merged into the action's data (an object); data of another kind is sent as it is when there are no inputs.
        JsonNode? value = request.Data is { ValueKind: not JsonValueKind.Null } data ? JsonNode.Parse(data.GetRawText()) : null;
        if (request.Inputs is { Count: > 0 } || value is null or JsonObject)
        {
            var merged = value as JsonObject ?? new JsonObject();
            foreach (var (key, text) in request.Inputs ?? new Dictionary<string, string>())
            {
                merged[key] = text;
            }

            value = merged;
        }

        var me = await db.Users.AsNoTracking().Where(u => u.Id == currentUser.UserId).Select(u => u.DisplayName).SingleAsync(ct);
        var execute = request.Type == "Action.Execute";
        var activity = new JsonObject
        {
            ["type"] = execute ? "invoke" : "message",
            ["id"] = Guid.CreateVersion7().ToString("N"),
            ["timestamp"] = clock.GetUtcNow(),
            ["replyToId"] = request.MessageId.ToString("N"),
            ["from"] = new JsonObject { ["id"] = currentUser.UserId.ToString("N"), ["name"] = me },
            ["recipient"] = new JsonObject { ["id"] = bot.Id.ToString("N"), ["name"] = bot.Name },
            ["conversation"] = new JsonObject
            {
                ["id"] = request.ConversationId.ToString("N"),
                ["conversationType"] = inChannel ? "channel" : place.Type == ConversationType.Group ? "groupChat" : "personal",
            },
        };
        if (inChannel)
        {
            activity["channelData"] = new JsonObject
            {
                ["team"] = new JsonObject { ["id"] = place.TeamId!.Value.ToString("N") }, ["channel"] = new JsonObject { ["id"] = place.ChannelId!.Value.ToString("N") },
            };
        }

        if (execute)
        {
            activity["name"] = "adaptiveCard/action";
            activity["value"] = new JsonObject { ["action"] = new JsonObject { ["type"] = "Action.Execute", ["verb"] = request.Verb, ["data"] = value } };
        }
        else
        {
            activity["value"] = value;
        }

        db.BotActivities.Add(new BotActivity { BotId = bot.Id, Payload = activity.ToJsonString(JsonSerializerOptions.Web) });
        await db.SaveChangesAsync(ct);
        signal.Wake();
    }
}
