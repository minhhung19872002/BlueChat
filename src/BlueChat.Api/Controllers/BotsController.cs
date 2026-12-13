using System.Text.Json;
using BlueChat.Api.Web;
using BlueChat.Application.Features.Apps;
using BlueChat.Application.Features.Chat;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>The organisation's bots for admins (T-212, docs/00 D91).</summary>
[ApiController]
[Authorize]
[Route("api/v1/admin/bots")]
public sealed class AdminBotsController(IMediator mediator) : ControllerBase
{
    [HttpGet]
    [RequirePermission(Permissions.PoliciesView)]
    public async Task<ApiResponse<IReadOnlyList<BotDto>>> List(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetBots(), ct));

    [HttpPost]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<BotDto>> Create(BotBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveBot(null, body.Name, body.Description, body.BlueIdClientId, body.Endpoint, body.Enabled), ct));

    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<BotDto>> Update(Guid id, BotBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveBot(id, body.Name, body.Description, body.BlueIdClientId, body.Endpoint, body.Enabled), ct));

    /// <summary>A new signing key, shown once; the old one stops working.</summary>
    [HttpPost("{id:guid}/key")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<BotDto>> RenewKey(Guid id, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new RenewBotKey(id), ct));

    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<bool>> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteBot(id), ct);
        return ApiResponse.Ok(true);
    }
}

/// <summary>Bots for people: chat with one; team owners add one to a team.</summary>
[ApiController]
[Authorize]
[SelfGuarded("Bots of the caller's own organisation (tenant filter); a personal chat is the caller's own; team bots need team membership, installing needs ownership.")]
public sealed class PeopleBotsController(IMediator mediator) : ControllerBase
{
    [HttpGet("api/v1/bots")]
    public async Task<ApiResponse<IReadOnlyList<BotInfo>>> Available(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetAvailableBots(), ct));

    [HttpPost("api/v1/bots/{id:guid}/chat")]
    public async Task<ApiResponse<ConversationDto>> Chat(Guid id, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new OpenBotChat(id), ct));

    [HttpGet("api/v1/teams/{teamId:guid}/bots")]
    public async Task<ApiResponse<IReadOnlyList<BotInfo>>> TeamBots(Guid teamId, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetTeamBots(teamId), ct));

    [HttpPost("api/v1/teams/{teamId:guid}/bots")]
    public async Task<ApiResponse<IReadOnlyList<BotInfo>>> Install(Guid teamId, InstallBotBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new InstallTeamBot(teamId, body.BotId), ct));

    [HttpGet("api/v1/chats/{conversationId:guid}/bots")]
    public async Task<ApiResponse<IReadOnlyList<BotInfo>>> ChatBots(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChatBots(conversationId), ct));

    [HttpPost("api/v1/chats/{conversationId:guid}/bots")]
    public async Task<ApiResponse<IReadOnlyList<BotInfo>>> InstallInChat(Guid conversationId, InstallBotBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new InstallChatBot(conversationId, body.BotId), ct));

    [HttpDelete("api/v1/chats/{conversationId:guid}/bots/{botId:guid}")]
    public async Task<ApiResponse<bool>> UninstallFromChat(Guid conversationId, Guid botId, CancellationToken ct)
    {
        await mediator.Send(new UninstallChatBot(conversationId, botId), ct);
        return ApiResponse.Ok(true);
    }

    [HttpDelete("api/v1/teams/{teamId:guid}/bots/{botId:guid}")]
    public async Task<ApiResponse<bool>> Uninstall(Guid teamId, Guid botId, CancellationToken ct)
    {
        await mediator.Send(new UninstallTeamBot(teamId, botId), ct);
        return ApiResponse.Ok(true);
    }
}

/// <summary>
/// The Bot API (D91), called with the bot's BlueID application token (role Chat.Bot): messages into conversations it is installed in,
/// updates and deletions of its own, proactive personal chats, new channel posts, activity feed notifications.
/// </summary>
[ApiController]
[Authorize]
[Route("api/v1/bot")]
[SelfGuarded("Only a bot's application token reaches this path (BotIdentity); every action checks the bot is installed where it acts.")]
public sealed class BotApiController(IMediator mediator) : ControllerBase
{
    [HttpPost("conversations/{conversationId:guid}/activities")]
    public async Task<ApiResponse<MessageDto>> Send(Guid conversationId, BotActivityBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SendBotActivity(conversationId, body.Text, body.Card), ct));

    [HttpPut("conversations/{conversationId:guid}/activities/{messageId:guid}")]
    public async Task<ApiResponse<MessageDto>> Update(Guid conversationId, Guid messageId, BotActivityBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new UpdateBotActivity(conversationId, messageId, body.Text ?? ""), ct));

    [HttpDelete("conversations/{conversationId:guid}/activities/{messageId:guid}")]
    public async Task<ApiResponse<bool>> Delete(Guid conversationId, Guid messageId, CancellationToken ct)
    {
        await mediator.Send(new DeleteBotActivity(conversationId, messageId), ct);
        return ApiResponse.Ok(true);
    }

    [HttpPost("conversations")]
    public async Task<ApiResponse<object>> Create(BotConversationBody body, CancellationToken ct) =>
        ApiResponse.Ok<object>(new { id = await mediator.Send(new CreateBotConversation(body.UserId), ct) });

    [HttpPost("teams/{teamId:guid}/channels/{channelId:guid}/posts")]
    public async Task<ApiResponse<ChannelPostDto>> Post(Guid teamId, Guid channelId, BotActivityBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new PostBotChannelMessage(teamId, channelId, body.Text, body.Card), ct));

    [HttpPost("notifications")]
    public async Task<ApiResponse<bool>> Notify(BotNotificationBody body, CancellationToken ct)
    {
        await mediator.Send(new SendBotNotification(body.UserId, body.ConversationId, body.Text, body.Preview, body.UserIds, body.AllMembers, body.ChainId), ct);
        return ApiResponse.Ok(true);
    }
}

public sealed record BotBody(string Name, string? Description, string BlueIdClientId, string Endpoint, bool Enabled = true);

public sealed record InstallBotBody(Guid BotId);

public sealed record BotActivityBody(string? Text, JsonElement? Card = null);

public sealed record BotConversationBody(Guid UserId);

public sealed record BotNotificationBody(Guid? UserId, string? Text, string? Preview = null, Guid? ConversationId = null, IReadOnlyList<Guid>? UserIds = null,
    bool AllMembers = false, long? ChainId = null);
