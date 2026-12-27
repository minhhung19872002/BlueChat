using System.Text.Json;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Common;

/// <summary>
/// Open calendars follow at once (BUG-199): after a request that puts a meeting on calendars, changes it or takes it off, the organiser
/// and everyone invited, before or after it, get "meeting.changed" and look again. An answer concerns only the organiser and whoever gave it.
/// </summary>
public sealed class MeetingChangedBehavior<TRequest, TResponse>(BlueChatDbContext db, ICurrentUser currentUser, IUserEventPublisher events, TimeProvider clock)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        Guid? changed = request switch
        {
            UpdateMeeting r => r.MeetingId,
            CancelMeeting r => r.MeetingId,
            ChangeOccurrence r => r.MeetingId,
            CancelOccurrence r => r.MeetingId,
            ForwardMeeting r => r.MeetingId,
            RespondToMeeting r => r.MeetingId,
            AnswerForGuest r => r.MeetingId,
            RenewMeetingJoinInfo r => r.MeetingId,
            _ => null,
        };
        // Those an update takes off the list are told too, so they are read before it.
        var people = request is UpdateMeeting or ChangeOccurrence ? await InvitedAsync(changed!.Value, cancellationToken) : [];
        var response = await next(cancellationToken);
        changed ??= request is CreateMeeting && response is CreatedMeetingDto created ? created.Meeting.Id : null;
        if (changed is not { } meetingId)
        {
            return response;
        }

        var meeting = await db.Meetings.AsNoTracking().Where(m => m.Id == meetingId).Select(m => new { m.TenantId, m.OrganizerId })
            .FirstOrDefaultAsync(cancellationToken);
        if (meeting is null)
        {
            return response;
        }

        people.Add(meeting.OrganizerId);
        if (request is not AnswerForGuest)
        {
            people.Add(currentUser.UserId);
        }

        if (request is not (RespondToMeeting or AnswerForGuest))
        {
            people.UnionWith(await InvitedAsync(meetingId, cancellationToken));
        }

        var payload = JsonSerializer.SerializeToElement(new { meetingId }, ValkeyUserEventPublisher.Json);
        var now = clock.GetUtcNow();
        await events.PublishManyAsync(people.Where(id => id != Guid.Empty)
            .Select(id => new UserEvent(Guid.CreateVersion7(), meeting.TenantId, id, "meeting.changed", payload, now)).ToList(), cancellationToken);
        return response;
    }

    private async Task<HashSet<Guid>> InvitedAsync(Guid meetingId, CancellationToken ct) =>
        (await db.MeetingInvitees.AsNoTracking().Where(i => i.MeetingId == meetingId && i.UserId != null).Select(i => i.UserId!.Value).ToListAsync(ct)).ToHashSet();
}
