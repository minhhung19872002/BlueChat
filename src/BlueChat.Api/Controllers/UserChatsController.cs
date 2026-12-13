using BlueChat.Api.Web;
using BlueChat.Application.Features.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>
/// An organisation's application reading one person's chat messages as they change (role Chat.Messages.Read.All, Graph
/// <c>/users/{id}/chats/getAllMessages/delta</c>; T-215, docs/00 D89). The links it returns carry the state; nothing else is kept.
/// </summary>
[ApiController]
[Route("api/v1/users/{userId:guid}/chats/messages")]
[SelfGuarded("Only an organisation's application token with Chat.Messages.Read.All reaches it (OrganisationApps); the tenant filter keeps it to that organisation's people, and only what the person may read in each chat is returned.")]
public sealed class UserChatsController(IMediator mediator) : ControllerBase
{
    public sealed record DeltaPage(IReadOnlyList<MessageDto> Value, string? NextLink, string? DeltaLink);

    /// <summary>Graph's query names: <c>$top</c> (at most 50), <c>$filter=lastModifiedDateTime gt …</c>, <c>$skiptoken</c>, <c>$deltatoken</c>.</summary>
    [HttpGet("delta")]
    public async Task<ApiResponse<DeltaPage>> Delta(Guid userId, [FromQuery(Name = "$top")] int? top, [FromQuery(Name = "$filter")] string? filter,
        [FromQuery(Name = "$skiptoken")] string? skipToken, [FromQuery(Name = "$deltatoken")] string? deltaToken, CancellationToken ct)
    {
        if (!OrganisationApps.IsApp(User))
        {
            throw AppException.Forbidden("insufficient_scope");
        }

        DateTimeOffset? after = null;
        if (filter is not null)
        {
            const string prefix = "lastModifiedDateTime gt ";
            after = filter.StartsWith(prefix, StringComparison.Ordinal) && DateTimeOffset.TryParse(filter[prefix.Length..], System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed)
                ? parsed
                : throw AppException.BadRequest("delta_filter_invalid");
        }

        var page = await mediator.Send(new GetUserChatMessagesDelta(userId, top, after, skipToken, deltaToken), ct);
        var self = $"{Request.Scheme}://{Request.Host}{Request.PathBase}{Request.Path}";
        return ApiResponse.Ok(new DeltaPage(page.Value,
            page.NextToken is { } next ? $"{self}?$skiptoken={next}" : null,
            page.DeltaToken is { } delta ? $"{self}?$deltatoken={delta}" : null));
    }
}
