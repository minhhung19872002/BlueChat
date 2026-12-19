using BlueChat.Api.Web;
using BlueChat.Application.Features.People;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

[ApiController]
[Route("api/v1/people")]
[SelfGuarded("Directory lookup inside the caller's own organisation: the tenant filter limits rows, guests are refused.")]
public sealed class PeopleController(IMediator mediator) : ControllerBase
{
    [HttpGet]
    public async Task<ApiResponse<IReadOnlyList<PersonDto>>> Search([FromQuery] string q, [FromQuery] int limit = 20, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new SearchPeople(q, limit), ct));

    /// <summary>Directory groups for the new chat's "To", with their people (T-635, "Chat with groups").</summary>
    [HttpGet("groups")]
    public async Task<ApiResponse<IReadOnlyList<ChatGroupDto>>> Groups([FromQuery] string q, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SearchChatGroups(q), ct));

    /// <summary>One person for their profile card (T-344).</summary>
    [HttpGet("{userId:guid}")]
    public async Task<ApiResponse<PersonProfileDto>> Get(Guid userId, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetPerson(userId), ct));

    /// <summary>How they say their name (T-751), played from their profile card.</summary>
    [HttpGet("{userId:guid}/name-pronunciation")]
    public async Task<IActionResult> NamePronunciation(Guid userId, CancellationToken ct)
    {
        var audio = await mediator.Send(new GetNamePronunciation(userId), ct);
        Response.RegisterForDisposeAsync(audio);
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "private, no-cache";
        return File(audio.Content, audio.ContentType.StartsWith("audio/", StringComparison.Ordinal) ? audio.ContentType : "application/octet-stream");
    }
}
