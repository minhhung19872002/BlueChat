using BlueChat.Api.Web;
using BlueChat.Application.Features.Calls;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Voicemail (T-760): left by the caller of an unanswered one-on-one call, listed, played, marked and deleted by the person called.</summary>
[ApiController]
[Route("api/v1")]
[SelfGuarded("Only the caller of the call leaves a voicemail; only the person called reads, marks or deletes it.")]
public sealed class VoicemailsController(IMediator mediator) : ControllerBase
{
    /// <summary>Whether I may leave a voicemail after this call I placed, to whom, and how long it may be.</summary>
    [HttpGet("calls/{callId:guid}/voicemail")]
    public async Task<ApiResponse<VoicemailTargetDto>> Target(Guid callId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetVoicemailTarget(callId), ct));

    /// <summary>The recording is the request body (at most 4 MB); its type comes from its bytes; <paramref name="seconds"/> is its length.</summary>
    [HttpPost("calls/{callId:guid}/voicemail")]
    [RequestSizeLimit(VoicemailRules.MaxBytes + 1024)]
    public async Task<ApiResponse<object>> Leave(Guid callId, [FromQuery] int seconds, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        return ApiResponse.Ok<object>(new { id = await mediator.Send(new LeaveVoicemail(callId, buffer.ToArray(), seconds), ct) });
    }

    /// <summary>The greeting of the person I called (T-761), while I may leave them a voicemail.</summary>
    [HttpGet("calls/{callId:guid}/voicemail/greeting")]
    public async Task<IActionResult> CalleeGreeting(Guid callId, CancellationToken ct) => Audio(await mediator.Send(new GetCalleeVoicemailGreeting(callId), ct));

    /// <summary>My greeting (T-761): the recording is the request body (at most 2 MB, a minute).</summary>
    [HttpPut("me/voicemail-greeting")]
    [RequestSizeLimit(VoicemailGreetingRules.MaxBytes + 1024)]
    public async Task<ApiResponse<object>> SetGreeting(CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        await mediator.Send(new SetVoicemailGreeting(buffer.ToArray()), ct);
        return ApiResponse.Ok<object>(new { saved = true });
    }

    [HttpGet("me/voicemail-greeting")]
    public async Task<IActionResult> MyGreeting(CancellationToken ct) => Audio(await mediator.Send(new GetMyVoicemailGreeting(), ct));

    [HttpDelete("me/voicemail-greeting")]
    public async Task<ApiResponse<object>> DeleteGreeting(CancellationToken ct)
    {
        await mediator.Send(new DeleteVoicemailGreeting(), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }

    [HttpGet("me/voicemails")]
    public async Task<ApiResponse<IReadOnlyList<VoicemailDto>>> Mine(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetMyVoicemails(), ct));

    [HttpGet("me/voicemails/{id:guid}/audio")]
    public async Task<IActionResult> Audio(Guid id, CancellationToken ct) => Audio(await mediator.Send(new GetVoicemailAudio(id), ct));

    private FileStreamResult Audio(BlueChat.Infrastructure.Storage.StoredObject audio)
    {
        Response.RegisterForDisposeAsync(audio);
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "private, no-cache";
        return File(audio.Content, audio.ContentType.StartsWith("audio/", StringComparison.Ordinal) ? audio.ContentType : "application/octet-stream");
    }

    public sealed record ReadBody(bool Read);

    [HttpPut("me/voicemails/{id:guid}/read")]
    public async Task<ApiResponse<object>> Mark(Guid id, ReadBody body, CancellationToken ct)
    {
        await mediator.Send(new MarkVoicemail(id, body.Read), ct);
        return ApiResponse.Ok<object>(new { read = body.Read });
    }

    [HttpDelete("me/voicemails/{id:guid}")]
    public async Task<ApiResponse<object>> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteVoicemail(id), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }
}
