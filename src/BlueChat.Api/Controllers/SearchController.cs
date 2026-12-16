using BlueChat.Api.Web;
using BlueChat.Application.Features.Search;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>One search across BlueChat (spec 8.6).</summary>
[ApiController]
[Route("api/v1/search")]
[SelfGuarded("Results are limited, inside the query, to what the caller may read.")]
public sealed class SearchController(IMediator mediator) : ControllerBase
{
    [HttpGet]
    public async Task<ApiResponse<SearchResultsDto>> Search([FromQuery] string? q, [FromQuery] SearchScope scope = SearchScope.All, [FromQuery] Guid? from = null,
        [FromQuery] DateTimeOffset? after = null, [FromQuery] DateTimeOffset? before = null, [FromQuery] bool hasFile = false, [FromQuery] bool mentionsMe = false,
        [FromQuery] int limit = 20, [FromQuery] Guid? teamId = null, [FromQuery] Guid? channelId = null, [FromQuery] string? cursor = null,
        [FromQuery] string? fileType = null, [FromQuery] string? subject = null, [FromQuery] Guid? chatId = null, [FromQuery] bool hideApps = false,
        CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new GlobalSearch(q ?? "", scope, from, after, before, hasFile, mentionsMe, limit, teamId, channelId, cursor, fileType,
            subject, chatId, hideApps), ct));
}
