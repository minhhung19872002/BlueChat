using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

public sealed record RecapRoomDto(Guid CallId, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, int People);

public sealed record RecapPollDto(Guid Id, Guid MessageId, string Question, bool Closed);

/// <summary>A recording of the meeting (T-174): its state, length and expiry; the player opens it by id.</summary>
public sealed record RecapRecordingDto(Guid Id, Guid CallId, RecordingStatus Status, DateTimeOffset StartedAt, long DurationMs, DateTimeOffset? ExpiresAt);

/// <summary>
/// After a meeting (T-177, spec 9.3 "tổng kết sau họp"): each time it met and how many came, its chat (by message count, to
/// open it), its notes, its Q&amp;A, its polls; attendance for those who run it. Recordings join when T-174 lands.
/// </summary>
public sealed record MeetingRecapDto(Guid MeetingId, string Title, Guid ConversationId, IReadOnlyList<RecapRoomDto> Rooms, int ChatMessages,
    MeetingNoteDto? Notes, int Questions, int AnsweredQuestions, IReadOnlyList<RecapPollDto> Polls, bool CanSeeAttendance,
    IReadOnlyList<RecapRecordingDto>? Recordings = null);

public sealed record GetMeetingRecap(Guid MeetingId) : IRequest<MeetingRecapDto>;

public sealed class GetMeetingRecapHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access) : IRequestHandler<GetMeetingRecap, MeetingRecapDto>
{
    public async Task<MeetingRecapDto> Handle(GetMeetingRecap request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        var runs = Organizers.Includes(meeting, currentUser.UserId);
        var rooms = await db.Calls.AsNoTracking().Where(c => c.ConversationId == meeting.ConversationId).OrderByDescending(c => c.CreatedAt).Take(50)
            .Select(c => new RecapRoomDto(c.Id, c.CreatedAt, c.EndedAt, db.CallAttendance.Where(a => a.CallId == c.Id).Select(a => a.UserId).Distinct().Count()))
            .ToListAsync(ct);
        // People's messages only (not the call events the chat also holds).
        var messages = await db.Messages.AsNoTracking().CountAsync(m => m.ConversationId == meeting.ConversationId && m.Kind == MessageKind.Text
            && m.DeletedAt == null, ct);
        var note = await db.MeetingNotes.AsNoTracking().FirstOrDefaultAsync(n => n.MeetingId == meeting.Id, ct);
        var questions = await db.MeetingQuestions.AsNoTracking().Where(q => q.MeetingId == meeting.Id && q.State == QuestionState.Published)
            .GroupBy(q => 1).Select(g => new { Total = g.Count(), Answered = g.Count(q => q.Answered) }).FirstOrDefaultAsync(ct);
        var polls = await db.Polls.AsNoTracking().Where(p => p.ConversationId == meeting.ConversationId).OrderBy(p => p.CreatedAt)
            .Select(p => new RecapPollDto(p.Id, p.MessageId, p.Question, p.ClosedAt != null)).ToListAsync(ct);
        var recordings = await db.Recordings.AsNoTracking().Where(r => r.ConversationId == meeting.ConversationId).OrderBy(r => r.CreatedAt)
            .Select(r => new RecapRecordingDto(r.Id, r.CallId, r.Status, r.CreatedAt, r.DurationMs, r.ExpiresAt)).ToListAsync(ct);
        return new MeetingRecapDto(meeting.Id, meeting.Title, meeting.ConversationId, rooms, messages,
            note is null ? null : new MeetingNoteDto(note.Html, note.Text, note.Version, note.UpdatedBy, note.UpdatedAt),
            questions?.Total ?? 0, questions?.Answered ?? 0, polls, runs, recordings);
    }
}
