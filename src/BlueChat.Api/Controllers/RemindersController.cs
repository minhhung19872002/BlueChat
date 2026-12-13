using BlueChat.Api.Web;
using BlueChat.Application.Features.Chat;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>The caller's own message reminders (T-046): private to them, on chat and channel messages they may read.</summary>
[ApiController]
[Route("api/v1/me/reminders")]
[SelfGuarded("Every reminder belongs to the caller (rows are matched on the caller's user id) and is set only on a message the caller may read now.")]
public sealed class RemindersController(IMediator mediator) : ControllerBase
{
    [HttpGet]
    public async Task<ApiResponse<IReadOnlyList<MessageReminderDto>>> List([FromQuery] ReminderStatus? status = null, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new GetMessageReminders(status), ct));

    [HttpPut("{messageId:guid}")]
    public async Task<ApiResponse<MessageReminderDto>> Set(Guid messageId, SetReminderRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetMessageReminder(messageId, request.DueAt), ct));

    [HttpPut("{messageId:guid}/completed")]
    public async Task<ApiResponse<MessageReminderDto>> Complete(Guid messageId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CompleteMessageReminder(messageId, true), ct));

    [HttpDelete("{messageId:guid}/completed")]
    public async Task<ApiResponse<MessageReminderDto>> Reopen(Guid messageId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CompleteMessageReminder(messageId, false), ct));

    [HttpDelete("{messageId:guid}")]
    public async Task<ApiResponse<object>> Remove(Guid messageId, CancellationToken ct)
    {
        await mediator.Send(new RemoveMessageReminder(messageId), ct);
        return ApiResponse.Ok<object>(new { removed = true });
    }
}

public sealed record SetReminderRequest(DateTimeOffset DueAt);
