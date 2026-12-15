using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// A meeting's notes (T-173, spec 9.3 "ghi chú cuộc họp, soạn chung"): one rich-text page its people write together, kept
/// after the meeting. As with a channel's notes (T-084), a save names the version it started from and a save from an
/// older one is refused (<c>note_changed</c>), so nobody silently overwrites another person's edit; everyone in the
/// meeting's chat is told to reload ("meeting.notes"). The HTML goes through the message sanitiser.
/// </summary>
public sealed record MeetingNoteDto(string Html, string Text, int Version, Guid? UpdatedBy, DateTimeOffset? UpdatedAt);

public sealed record GetMeetingNote(Guid MeetingId) : IRequest<MeetingNoteDto>;

public sealed record SaveMeetingNote(Guid MeetingId, string Html, int BaseVersion) : IRequest<MeetingNoteDto>;

public sealed class SaveMeetingNoteValidator : AbstractValidator<SaveMeetingNote>
{
    public SaveMeetingNoteValidator()
    {
        RuleFor(r => r.Html).NotNull().MaximumLength(MessageContent.MaxHtmlLength).WithErrorCode("note_invalid");
        RuleFor(r => r.BaseVersion).GreaterThanOrEqualTo(0);
    }
}

public sealed class GetMeetingNoteHandler(BlueChatDbContext db, MeetingAccess access) : IRequestHandler<GetMeetingNote, MeetingNoteDto>
{
    public async Task<MeetingNoteDto> Handle(GetMeetingNote request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        var note = await db.MeetingNotes.AsNoTracking().FirstOrDefaultAsync(n => n.MeetingId == meeting.Id, ct);
        return note is null ? new MeetingNoteDto("", "", 0, null, null) : new MeetingNoteDto(note.Html, note.Text, note.Version, note.UpdatedBy, note.UpdatedAt);
    }
}

public sealed class SaveMeetingNoteHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, IUserEventPublisher events, TimeProvider clock,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies)
    : IRequestHandler<SaveMeetingNote, MeetingNoteDto>
{
    public async Task<MeetingNoteDto> Handle(SaveMeetingNote request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        // My meeting policy may leave me reading the notes only (T-616).
        if (!(await policies.MeetingAsync(currentUser.UserId, ct)).AllowSharedNotes)
        {
            throw AppException.Forbidden("meeting_notes_disabled");
        }

        var body = MessageContent.FromHtml(request.Html, new HashSet<Guid>());
        if (body.Text.Length > MessageContent.MaxTextLength)
        {
            throw AppException.BadRequest("note_invalid");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One meeting's note saves run one at a time, so the version check and the increment cannot interleave.
        await UserLock.AcquireAsync(db, currentUser.TenantId, meeting.Id, "meeting-note", ct);
        var note = await db.MeetingNotes.FirstOrDefaultAsync(n => n.MeetingId == meeting.Id, ct);
        if ((note?.Version ?? 0) != request.BaseVersion)
        {
            throw AppException.Conflict("note_changed");
        }

        if (note is null)
        {
            note = new MeetingNote { MeetingId = meeting.Id };
            db.MeetingNotes.Add(note);
        }

        note.Html = body.Html;
        note.Text = body.Text;
        note.Version++;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        var people = await db.ConversationMembers.AsNoTracking().Where(m => m.ConversationId == meeting.ConversationId && m.LeftAt == null)
            .Select(m => m.UserId).ToListAsync(ct);
        var payload = JsonSerializer.SerializeToElement(new { meetingId = meeting.Id, version = note.Version }, ValkeyUserEventPublisher.Json);
        var now = clock.GetUtcNow();
        await events.PublishManyAsync(people.Where(id => id != currentUser.UserId)
            .Select(userId => new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, userId, "meeting.notes", payload, now)).ToList(), ct);
        return new MeetingNoteDto(note.Html, note.Text, note.Version, note.UpdatedBy, note.UpdatedAt);
    }
}
