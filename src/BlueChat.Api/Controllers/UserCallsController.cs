using BlueChat.Api.Web;
using BlueChat.Application.Features.Calls;
using BlueChat.Application.Features.Meetings;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>
/// An organisation's application reading the recordings of a call outside a meeting that one of its people started (role Meetings.ReadWrite.All,
/// Graph <c>/users/{userId}/adhocCalls/{callId}/recordings</c>; T-215, docs/00 D89/D90).
/// </summary>
[ApiController]
[Route("api/v1/users/{userId:guid}/adhoc-calls/{callId:guid}/recordings")]
[SelfGuarded("Only an organisation's application token with Meetings.ReadWrite.All reaches it (OrganisationApps); the request acts as the person named in the path, who must have started the recordings and be one of the call's people.")]
public sealed class UserCallsController(IMediator mediator) : ControllerBase
{
    [HttpGet]
    public async Task<ApiResponse<IReadOnlyList<RecordingDto>>> List(Guid userId, Guid callId, CancellationToken ct)
    {
        await ActAsync(userId, ct);
        return ApiResponse.Ok(await mediator.Send(new GetAdhocCallRecordings(callId, userId), ct));
    }

    [HttpGet("{recordingId:guid}")]
    public async Task<ApiResponse<RecordingDto>> Get(Guid userId, Guid callId, Guid recordingId, CancellationToken ct) =>
        ApiResponse.Ok(await OneAsync(userId, callId, recordingId, ct));

    [HttpGet("{recordingId:guid}/files/{file}")]
    public async Task<IActionResult> File(Guid userId, Guid callId, Guid recordingId, string file,
        [FromServices] BlueChat.Infrastructure.Storage.IObjectStore store, CancellationToken ct)
    {
        await OneAsync(userId, callId, recordingId, ct);
        return await RecordingFiles.ServeAsync(this, mediator, store, recordingId, file, ct);
    }

    private async Task<RecordingDto> OneAsync(Guid userId, Guid callId, Guid recordingId, CancellationToken ct)
    {
        await ActAsync(userId, ct);
        return (await mediator.Send(new GetAdhocCallRecordings(callId, userId), ct)).FirstOrDefault(r => r.Id == recordingId)
            ?? throw AppException.NotFound("recording_not_found");
    }

    private async Task ActAsync(Guid userId, CancellationToken ct)
    {
        if (!OrganisationApps.IsApp(User))
        {
            throw AppException.Forbidden("insufficient_scope");
        }

        await mediator.Send(new ActAsMeetingOrganiser(userId), ct);
    }
}
