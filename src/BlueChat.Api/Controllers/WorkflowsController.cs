using BlueChat.Api.Web;
using BlueChat.Application.Features.Apps;
using BlueChat.Infrastructure.Common;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Workflows (T-911): messages posted into a chat or channel on a schedule, managed by their owner.</summary>
[ApiController]
[Route("api/v1/workflows")]
[SelfGuarded("Workflows belong to their owner (handlers filter by owner; creating one needs the right to post there, checked again at each run).")]
public sealed class WorkflowsController(IMediator mediator) : ControllerBase
{
    public sealed record CreateBody(Guid? ConversationId, Guid? TeamId, Guid? ChannelId, WorkflowDraft Draft);

    public sealed record EnabledBody(bool Enabled);

    public sealed record CoOwnersBody(IReadOnlyList<Guid> UserIds);

    public sealed record RunBody(Guid RunId, Guid ConversationId, Guid MessageId, Guid? TeamId, Guid? ChannelId, string? Text);

    [HttpGet]
    public async Task<ApiResponse<IReadOnlyList<WorkflowDto>>> Mine([FromQuery] Guid? conversationId, [FromQuery] Guid? channelId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMyWorkflows(conversationId, channelId), ct));

    [HttpPost]
    public async Task<ApiResponse<WorkflowDto>> Create(CreateBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateWorkflow(body.ConversationId, body.TeamId, body.ChannelId, body.Draft), ct));

    [HttpPut("{id:guid}")]
    public async Task<ApiResponse<WorkflowDto>> Update(Guid id, WorkflowDraft body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new UpdateWorkflow(id, body), ct));

    [HttpPut("{id:guid}/enabled")]
    public async Task<ApiResponse<WorkflowDto>> SetEnabled(Guid id, EnabledBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetWorkflowEnabled(id, body.Enabled), ct));

    /// <summary>Who owns it with its owner (T-916): the whole list.</summary>
    [HttpPut("{id:guid}/co-owners")]
    public async Task<ApiResponse<WorkflowDto>> SetCoOwners(Guid id, CoOwnersBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetWorkflowCoOwners(id, body.UserIds), ct));

    /// <summary>Runs one of my workflows on a message (T-914).</summary>
    [HttpPost("{id:guid}/run")]
    public async Task<ApiResponse<WorkflowDto>> Run(Guid id, RunBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RunWorkflow(id, body.RunId, body.ConversationId, body.MessageId, body.TeamId, body.ChannelId, body.Text), ct));

    [HttpDelete("{id:guid}")]
    public async Task<ApiResponse<bool>> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteWorkflow(id), ct);
        return ApiResponse.Ok(true);
    }
}
