using System.Globalization;
using BlueChat.Api.Web;
using BlueChat.Application.Features.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>
/// An organisation's application reading messages page by page (T-215, docs/00 D89): one person's chat messages (role Chat.Messages.Read.All,
/// Graph <c>/users/{id}/chats/getAllMessages</c> and its <c>delta</c>) and all of a team's channel messages (role Channel.Messages.Read.All,
/// Graph <c>/teams/{id}/channels/getAllMessages</c>). The links returned carry the state; nothing else is kept.
/// </summary>
[ApiController]
[Route("api/v1")]
[SelfGuarded("Only an organisation's application token with Chat.Messages.Read.All or Channel.Messages.Read.All reaches it (OrganisationApps); the tenant filter keeps it to that organisation, and a person's chats are read only within what that person may read.")]
public sealed class UserChatsController(IMediator mediator) : ControllerBase
{
    public sealed record MessagePage(IReadOnlyList<MessageDto> Value, string? NextLink, string? DeltaLink);

    /// <summary>The chats a person is in (Graph <c>/users/{id}/chats</c>).</summary>
    [HttpGet("users/{userId:guid}/chats")]
    public async Task<ApiResponse<IReadOnlyList<OrganisationChatDto>>> Chats(Guid userId, CancellationToken ct)
    {
        RequireApp();
        return ApiResponse.Ok(await mediator.Send(new GetOrganisationUserChats(userId), ct));
    }

    /// <summary>The teams a person is in (Graph <c>/users/{id}/joinedTeams</c>), with role Team.Read.All.</summary>
    [HttpGet("users/{userId:guid}/teams")]
    public async Task<ApiResponse<IReadOnlyList<BlueChat.Application.Features.Teams.OrganisationTeamDto>>> Teams(Guid userId, CancellationToken ct)
    {
        RequireApp();
        return ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Teams.GetOrganisationUserTeams(userId), ct));
    }

    /// <summary>One chat (Graph <c>/chats/{id}</c>); a person reads theirs through the chat list.</summary>
    [HttpGet("chats/{chatId:guid}")]
    public async Task<ApiResponse<OrganisationChatDto>> Chat(Guid chatId, CancellationToken ct)
    {
        RequireApp();
        return ApiResponse.Ok(await mediator.Send(new GetOrganisationChat(chatId), ct));
    }

    /// <summary>Graph's query names: <c>$top</c> (at most 50), <c>$filter=lastModifiedDateTime gt … [and lastModifiedDateTime lt …]</c>, <c>$skiptoken</c>.</summary>
    [HttpGet("users/{userId:guid}/chats/messages")]
    public async Task<ApiResponse<MessagePage>> ChatMessages(Guid userId, [FromQuery(Name = "$top")] int? top, [FromQuery(Name = "$filter")] string? filter,
        [FromQuery(Name = "$skiptoken")] string? skipToken, CancellationToken ct)
    {
        RequireApp();
        var (after, before) = Range(filter);
        return Links(await mediator.Send(new GetUserChatMessages(userId, top, after, before, skipToken), ct));
    }

    /// <summary>The same with <c>$deltatoken</c>; the filter takes only <c>gt</c>.</summary>
    [HttpGet("users/{userId:guid}/chats/messages/delta")]
    public async Task<ApiResponse<MessagePage>> Delta(Guid userId, [FromQuery(Name = "$top")] int? top, [FromQuery(Name = "$filter")] string? filter,
        [FromQuery(Name = "$skiptoken")] string? skipToken, [FromQuery(Name = "$deltatoken")] string? deltaToken, CancellationToken ct)
    {
        RequireApp();
        var (after, before) = Range(filter);
        if (before is not null)
        {
            throw AppException.BadRequest("delta_filter_invalid");
        }

        return Links(await mediator.Send(new GetUserChatMessagesDelta(userId, top, after, skipToken, deltaToken), ct));
    }

    [HttpGet("teams/{teamId:guid}/channels/messages")]
    public async Task<ApiResponse<MessagePage>> ChannelMessages(Guid teamId, [FromQuery(Name = "$top")] int? top, [FromQuery(Name = "$filter")] string? filter,
        [FromQuery(Name = "$skiptoken")] string? skipToken, CancellationToken ct)
    {
        RequireApp();
        var (after, before) = Range(filter);
        return Links(await mediator.Send(new GetTeamChannelMessages(teamId, top, after, before, skipToken), ct));
    }

    [HttpGet("teams/{teamId:guid}/channels/{channelId:guid}/messages")]
    public async Task<ApiResponse<MessagePage>> OneChannelMessages(Guid teamId, Guid channelId, [FromQuery(Name = "$top")] int? top,
        [FromQuery(Name = "$filter")] string? filter, [FromQuery(Name = "$skiptoken")] string? skipToken, CancellationToken ct)
    {
        RequireApp();
        var (after, before) = Range(filter);
        return Links(await mediator.Send(new GetTeamChannelMessages(teamId, top, after, before, skipToken, channelId), ct));
    }

    [HttpGet("teams/{teamId:guid}/channels/{channelId:guid}/posts/{postId:guid}/replies")]
    public async Task<ApiResponse<MessagePage>> Replies(Guid teamId, Guid channelId, Guid postId, [FromQuery(Name = "$top")] int? top,
        [FromQuery(Name = "$skiptoken")] string? skipToken, CancellationToken ct)
    {
        RequireApp();
        return Links(await mediator.Send(new GetTeamChannelMessages(teamId, top, null, null, skipToken, channelId, postId), ct));
    }

    /// <summary>A channel's posts (not replies), with <c>$deltatoken</c>; the filter takes only <c>gt</c>.</summary>
    [HttpGet("teams/{teamId:guid}/channels/{channelId:guid}/messages/delta")]
    public async Task<ApiResponse<MessagePage>> ChannelDelta(Guid teamId, Guid channelId, [FromQuery(Name = "$top")] int? top,
        [FromQuery(Name = "$filter")] string? filter, [FromQuery(Name = "$skiptoken")] string? skipToken,
        [FromQuery(Name = "$deltatoken")] string? deltaToken, CancellationToken ct)
    {
        RequireApp();
        var (after, before) = Range(filter);
        if (before is not null)
        {
            throw AppException.BadRequest("delta_filter_invalid");
        }

        return Links(await mediator.Send(new GetChannelMessagesDelta(teamId, channelId, top, after, skipToken, deltaToken), ct));
    }

    private void RequireApp()
    {
        if (!OrganisationApps.IsApp(User))
        {
            throw AppException.Forbidden("insufficient_scope");
        }
    }

    /// <summary><c>lastModifiedDateTime gt X</c>, <c>lastModifiedDateTime lt Y</c>, or both joined with <c>and</c>.</summary>
    private static (DateTimeOffset? After, DateTimeOffset? Before) Range(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
        {
            return (null, null);
        }

        DateTimeOffset? after = null, before = null;
        foreach (var part in filter.Split(" and ", StringSplitOptions.TrimEntries))
        {
            var words = part.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (words is not ["lastModifiedDateTime", "gt" or "lt", var value]
                || !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
                || (words[1] == "gt" ? after : before) is not null)
            {
                throw AppException.BadRequest("delta_filter_invalid");
            }

            if (words[1] == "gt")
            {
                after = at;
            }
            else
            {
                before = at;
            }
        }

        return (after, before);
    }

    private ApiResponse<MessagePage> Links(OrganisationMessagePageDto page)
    {
        var self = $"{Request.Scheme}://{Request.Host}{Request.PathBase}{Request.Path}";
        return ApiResponse.Ok(new MessagePage(page.Value,
            page.NextToken is { } next ? $"{self}?$skiptoken={next}" : null,
            page.DeltaToken is { } delta ? $"{self}?$deltatoken={delta}" : null));
    }
}
