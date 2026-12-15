using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>One past meeting in my recaps list (T-346): when it last met, who organised it, and what its recap holds.</summary>
public sealed record MeetingRecapItemDto(Guid MeetingId, string Title, MeetingType Type, Guid OrganizerId, DateTimeOffset LastMetAt, bool Attended,
    bool HasRecording, bool HasNotes, bool Followed = false);

/// <summary>
/// My past meetings in one place, newest first (T-346). Microsoft Support "What's new in Microsoft Teams", July 2026 (read 2026-12-13): a
/// Meeting Recaps app to "review past meetings in one place" and filter them. A meeting counts once it has met (a call took place in its
/// chat); it is mine as for its recap: organiser, invitee or member of its chat. Filters: words of the title, only those I attended, only
/// those with a recording; <c>Before</c> pages on <see cref="MeetingRecapItemDto.LastMetAt"/>. Microsoft Support "Get started with the
/// Meeting Recaps app in Microsoft Teams" (read 2026-12-15): "Choose a filter, such as Meetings, Missed, and Followed" (T-613): missed are
/// those I organised or was invited to but never joined; followed are those I answered "Follow" (T-550).
/// </summary>
public sealed record GetMyMeetingRecaps(string? Query = null, bool AttendedOnly = false, bool WithRecording = false, DateTimeOffset? Before = null,
    int Limit = 30, bool MissedOnly = false, bool FollowedOnly = false) : IRequest<IReadOnlyList<MeetingRecapItemDto>>;

public sealed class GetMyMeetingRecapsValidator : AbstractValidator<GetMyMeetingRecaps>
{
    public GetMyMeetingRecapsValidator()
    {
        RuleFor(request => request.Query).MaximumLength(100).Must(query => query is null || !query.Contains('\0')).WithErrorCode("search_invalid");
        RuleFor(request => request.Limit).InclusiveBetween(1, 100);
    }
}

public sealed class GetMyMeetingRecapsHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetMyMeetingRecaps, IReadOnlyList<MeetingRecapItemDto>>
{
    public async Task<IReadOnlyList<MeetingRecapItemDto>> Handle(GetMyMeetingRecaps request, CancellationToken ct)
    {
        var me = currentUser.UserId;
        var before = request.Before ?? DateTimeOffset.MaxValue;
        var meetings = db.Meetings.AsNoTracking().Where(meeting => meeting.CancelledAt == null
            && (meeting.OrganizerId == me
                || db.MeetingInvitees.Any(invitee => invitee.MeetingId == meeting.Id && invitee.UserId == me)
                || db.ConversationMembers.Any(member => member.ConversationId == meeting.ConversationId && member.UserId == me && member.LeftAt == null)));
        if (!string.IsNullOrWhiteSpace(request.Query))
        {
            var pattern = LikePattern.Contains(request.Query.Trim());
            meetings = meetings.Where(meeting => EF.Functions.Like(BlueChatDbContext.Fold(meeting.Title), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter));
        }

        var rows = meetings.Select(meeting => new
        {
            meeting.Id, meeting.Title, meeting.Type, meeting.OrganizerId,
            LastMetAt = db.Calls.Where(call => call.ConversationId == meeting.ConversationId).Max(call => (DateTimeOffset?)call.CreatedAt),
            Attended = db.CallAttendance.Any(attendance => attendance.UserId == me
                && db.Calls.Any(call => call.Id == attendance.CallId && call.ConversationId == meeting.ConversationId)),
            HasRecording = db.Recordings.Any(recording => recording.ConversationId == meeting.ConversationId && recording.Status == RecordingStatus.Ready),
            HasNotes = db.MeetingNotes.Any(note => note.MeetingId == meeting.Id && note.Text != ""),
            Invited = meeting.OrganizerId == me || db.MeetingInvitees.Any(invitee => invitee.MeetingId == meeting.Id && invitee.UserId == me),
            Followed = db.MeetingInvitees.Any(invitee => invitee.MeetingId == meeting.Id && invitee.UserId == me && invitee.Response == MeetingResponse.Follow),
        }).Where(row => row.LastMetAt != null && row.LastMetAt < before);
        if (request.AttendedOnly)
        {
            rows = rows.Where(row => row.Attended);
        }

        if (request.MissedOnly)
        {
            rows = rows.Where(row => row.Invited && !row.Attended);
        }

        if (request.FollowedOnly)
        {
            rows = rows.Where(row => row.Followed);
        }

        if (request.WithRecording)
        {
            rows = rows.Where(row => row.HasRecording);
        }

        return (await rows.OrderByDescending(row => row.LastMetAt).ThenBy(row => row.Id).Take(request.Limit).ToListAsync(ct))
            .Select(row => new MeetingRecapItemDto(row.Id, row.Title, row.Type, row.OrganizerId, row.LastMetAt!.Value, row.Attended, row.HasRecording, row.HasNotes,
                row.Followed))
            .ToList();
    }
}
