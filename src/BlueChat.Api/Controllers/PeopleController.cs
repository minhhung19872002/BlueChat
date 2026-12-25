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

    /// <summary>Which of these people have a photo, and its version (T-968).</summary>
    [HttpPost("photos")]
    public async Task<ApiResponse<IReadOnlyList<PersonPhotoDto>>> Photos(PersonPhotosBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetPersonPhotos(body.UserIds ?? []), ct));

    /// <summary>A person's photo, 48, 96 or 240 pixels wide. The address carries the photo's version, so it can be kept for a day.</summary>
    [HttpGet("{userId:guid}/photo")]
    public async Task<IActionResult> Photo(Guid userId, [FromQuery] int size = 96, CancellationToken ct = default)
    {
        var photo = await mediator.Send(new GetPersonPhoto(userId, size), ct);
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "private, max-age=86400";
        return File(photo.Bytes, photo.ContentType);
    }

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

public sealed record PersonPhotosBody(IReadOnlyList<Guid>? UserIds);
