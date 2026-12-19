using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Calls;

public enum CallTimerAction
{
    Start,
    Pause,
    Resume,
    Reset,
    Stop,
}

/// <summary>
/// A timer on the meeting stage (T-746; Microsoft Support "Facilitator in Microsoft Teams meetings", read 2026-12-20: a timer "on the meeting
/// stage", which can be started, paused, reset and stopped). BlueChat has no assistant: the meeting's organisers and presenters set it from
/// the meeting controls, and everyone in the meeting sees it count down.
/// </summary>
public sealed record SetCallTimer(Guid CallId, CallTimerAction Action, int? Seconds) : IRequest<CallDto>;

public sealed class SetCallTimerValidator : AbstractValidator<SetCallTimer>
{
    public const int MaxSeconds = 4 * 60 * 60;

    public SetCallTimerValidator()
    {
        RuleFor(request => request.Action).IsInEnum();
        RuleFor(request => request.Seconds).NotNull().InclusiveBetween(10, MaxSeconds).When(request => request.Action == CallTimerAction.Start);
    }
}

public sealed class SetCallTimerHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access, MeetingRooms rooms, TimeProvider clock)
    : IRequestHandler<SetCallTimer, CallDto>
{
    public async Task<CallDto> Handle(SetCallTimer request, CancellationToken ct)
    {
        var call = await access.RequireAsync(request.CallId, ct);
        if (call.State == CallState.Ended)
        {
            throw AppException.Conflict("call_ended");
        }

        var meeting = await rooms.ForChatAsync(call.ConversationId, ct) ?? throw AppException.NotFound("meeting_not_found");
        var me = await db.CallParticipants.AsNoTracking().FirstOrDefaultAsync(p => p.CallId == call.Id && p.UserId == currentUser.UserId, ct);
        if (!Organizers.Includes(meeting, currentUser.UserId) && me is not { Role: CallRole.Presenter or CallRole.CoOrganizer or CallRole.Organizer })
        {
            throw AppException.Forbidden("call_timer_forbidden");
        }

        var now = clock.GetUtcNow();
        switch (request.Action)
        {
            case CallTimerAction.Start:
                call.TimerSeconds = request.Seconds;
                call.TimerEndsAt = now.AddSeconds(request.Seconds!.Value);
                call.TimerRemainingSeconds = null;
                break;
            case CallTimerAction.Pause when call.TimerEndsAt is { } endsAt:
                call.TimerRemainingSeconds = Math.Max(0, (int)Math.Ceiling((endsAt - now).TotalSeconds));
                call.TimerEndsAt = null;
                break;
            case CallTimerAction.Resume when call.TimerRemainingSeconds is { } left:
                call.TimerEndsAt = now.AddSeconds(left);
                call.TimerRemainingSeconds = null;
                break;
            case CallTimerAction.Reset when call.TimerSeconds is { } seconds:
                // Back to where it started, paused until someone starts it again.
                call.TimerEndsAt = null;
                call.TimerRemainingSeconds = seconds;
                break;
            case CallTimerAction.Stop:
                call.TimerSeconds = null;
                call.TimerEndsAt = null;
                call.TimerRemainingSeconds = null;
                break;
            default:
                throw AppException.Conflict("call_timer_state");
        }

        await db.SaveChangesAsync(ct);
        await access.PublishAsync(call, "call.changed", ct);
        return await access.DtoAsync(call, ct);
    }
}
