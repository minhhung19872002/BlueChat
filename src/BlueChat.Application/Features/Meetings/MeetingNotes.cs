using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Activity;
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
/// People who can open the notes can be @mentioned in them, and checklist items ticked (T-982, docs/00 D144).
/// </summary>
public sealed record MeetingNoteDto(string Html, string Text, int Version, Guid? UpdatedBy, DateTimeOffset? UpdatedAt);

/// <summary>Someone the notes may name (T-982).</summary>
public sealed record MeetingNotePersonDto(Guid UserId, string DisplayName);

/// <summary>Who can be mentioned in the notes: the people who can open them.</summary>
public sealed record GetMeetingNotePeople(Guid MeetingId) : IRequest<IReadOnlyList<MeetingNotePersonDto>>;

/// <summary>
/// Ticks or clears one checklist item (T-982). It applies to the note as it is now, whatever version the person was looking at, so two people
/// ticking at the same moment both keep their tick and nobody's text is touched.
/// </summary>
public sealed record CheckMeetingNoteItem(Guid MeetingId, Guid ItemId, bool Checked) : IRequest<MeetingNoteDto>;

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

/// <summary>
/// Who may be mentioned in a meeting's notes (T-982): the people who can open them (<see cref="MeetingAccess"/>), without bots and accounts that
/// are gone. The page is one and the same for everybody, so in a webinar, a town hall or a meeting hiding attendee names only those
/// whose names every attendee sees anyway: organisers and presenters.
/// </summary>
public sealed class MeetingNotePeople(BlueChatDbContext db)
{
    /// <param name="joining">People being invited in this very change, not in the database as invitees yet (T-991).</param>
    public async Task<IReadOnlyDictionary<Guid, string?>> OfAsync(Meeting meeting, CancellationToken ct, IReadOnlyCollection<Guid>? joining = null)
    {
        var added = joining ?? [];
        var invited = db.MeetingInvitees.Where(i => i.MeetingId == meeting.Id && i.UserId != null).Select(i => i.UserId!.Value);
        var members = db.ConversationMembers.Where(m => m.ConversationId == meeting.ConversationId && m.LeftAt == null).Select(m => m.UserId);
        var people = await db.Users.AsNoTracking()
            .Where(u => (u.Id == meeting.OrganizerId || invited.Contains(u.Id) || members.Contains(u.Id) || added.Contains(u.Id))
                && u.Status == UserStatus.Active && u.BotId == null && u.ApplicationClientId == null && u.ExternalTenantId == null)
            .ToDictionaryAsync(u => u.Id, u => (string?)u.DisplayName, ct);
        if (meeting.Type is not (MeetingType.Webinar or MeetingType.TownHall) && !MeetingOptionsDto.Read(meeting.Options).HideAttendeeNames)
        {
            return people;
        }

        var staff = OpenEventChatHandler.Staff(meeting);
        return people.Where(person => staff.Contains(person.Key)).ToDictionary();
    }
}

public sealed class GetMeetingNotePeopleHandler(MeetingAccess access, MeetingNotePeople people) : IRequestHandler<GetMeetingNotePeople, IReadOnlyList<MeetingNotePersonDto>>
{
    public async Task<IReadOnlyList<MeetingNotePersonDto>> Handle(GetMeetingNotePeople request, CancellationToken ct) =>
        [.. (await people.OfAsync(await access.RequireAsync(request.MeetingId, ct), ct)).Select(person => new MeetingNotePersonDto(person.Key, person.Value ?? ""))
            .OrderBy(person => person.DisplayName, StringComparer.CurrentCultureIgnoreCase)];
}

/// <summary>What every change of the notes shares: who may make it, one at a time, and telling the others to reload.</summary>
public sealed class MeetingNoteWriter(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, IUserEventPublisher events, TimeProvider clock,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies)
{
    public async Task<Meeting> RequireAsync(Guid meetingId, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(meetingId, ct);
        // My meeting policy may leave me reading the notes only (T-616).
        return (await policies.MeetingAsync(currentUser.UserId, ct)).AllowSharedNotes ? meeting : throw AppException.Forbidden("meeting_notes_disabled");
    }

    /// <summary>One meeting's note changes run one at a time, so the version check and the increment cannot interleave.</summary>
    public Task LockAsync(Meeting meeting, CancellationToken ct) => UserLock.AcquireAsync(db, currentUser.TenantId, meeting.Id, "meeting-note", ct);

    public async Task ChangedAsync(Meeting meeting, MeetingNote note, CancellationToken ct)
    {
        var people = await db.ConversationMembers.AsNoTracking().Where(m => m.ConversationId == meeting.ConversationId && m.LeftAt == null)
            .Select(m => m.UserId).ToListAsync(ct);
        var payload = JsonSerializer.SerializeToElement(new { meetingId = meeting.Id, version = note.Version }, ValkeyUserEventPublisher.Json);
        var now = clock.GetUtcNow();
        await events.PublishManyAsync(people.Where(id => id != currentUser.UserId)
            .Select(userId => new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, userId, "meeting.notes", payload, now)).ToList(), ct);
    }
}

public sealed class CheckMeetingNoteItemHandler(BlueChatDbContext db, MeetingNoteWriter writer) : IRequestHandler<CheckMeetingNoteItem, MeetingNoteDto>
{
    public async Task<MeetingNoteDto> Handle(CheckMeetingNoteItem request, CancellationToken ct)
    {
        var meeting = await writer.RequireAsync(request.MeetingId, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await writer.LockAsync(meeting, ct);
        var note = await db.MeetingNotes.FirstOrDefaultAsync(n => n.MeetingId == meeting.Id, ct);
        if (note is null || MessageContent.SetChecked(note.Html, request.ItemId, request.Checked) is not { } body)
        {
            throw AppException.NotFound("note_item_not_found");
        }

        var changed = note.Html != body.Html;
        if (changed)
        {
            note.Html = body.Html;
            note.Text = body.Text;
            note.Version++;
            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);
        if (changed)
        {
            await writer.ChangedAsync(meeting, note, ct);
        }

        return new MeetingNoteDto(note.Html, note.Text, note.Version, note.UpdatedBy, note.UpdatedAt);
    }
}

public sealed class SaveMeetingNoteHandler(BlueChatDbContext db, MeetingNoteWriter writer, MeetingNotePeople people, ActivityFeed activity)
    : IRequestHandler<SaveMeetingNote, MeetingNoteDto>
{
    public async Task<MeetingNoteDto> Handle(SaveMeetingNote request, CancellationToken ct)
    {
        var meeting = await writer.RequireAsync(request.MeetingId, ct);
        var body = MessageContent.FromNoteHtml(request.Html, await people.OfAsync(meeting, ct));
        // The ids given to checklist items count too: what is stored must be savable again.
        if (body.Text.Length > MessageContent.MaxTextLength || body.Html.Length > MessageContent.MaxHtmlLength)
        {
            throw AppException.BadRequest("note_invalid");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await writer.LockAsync(meeting, ct);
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

        await activity.NoteMentionsAsync(meeting.Id, meeting.ConversationId, meeting.Title, before: note.Html, after: body.Html, ct);
        note.Html = body.Html;
        note.Text = body.Text;
        note.Version++;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await writer.ChangedAsync(meeting, note, ct);
        await activity.PublishAsync(ct);
        return new MeetingNoteDto(note.Html, note.Text, note.Version, note.UpdatedBy, note.UpdatedAt);
    }
}

/// <summary>
/// The agenda written in the scheduling form (T-991, docs/00 D152): the meeting's shared notes, there from the moment the meeting is, or changed
/// together with it. It is part of the caller's unit of work, so without the meeting there is no agenda and nobody is told of a mention.
/// </summary>
public sealed class MeetingAgenda(BlueChatDbContext db, MeetingNoteWriter writer, MeetingNotePeople people, ActivityFeed activity)
{
    /// <summary>Whether someone with this meeting policy may write this agenda, as far as it can be told before the meeting exists.</summary>
    public static void Check(string? html, BlueChat.Infrastructure.Policies.MeetingPolicySettings policy)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return;
        }

        // My meeting policy may keep me from writing shared notes (T-616).
        if (!policy.AllowSharedNotes)
        {
            throw AppException.Forbidden("meeting_notes_disabled");
        }

        Fits(MessageContent.FromNoteHtml(html, new Dictionary<Guid, string?>()));
    }

    /// <summary>A new meeting's agenda; one without a word in it is none.</summary>
    public async Task StartAsync(Meeting meeting, string? html, IReadOnlyCollection<Guid> invited, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return;
        }

        var body = Fits(MessageContent.FromNoteHtml(html, await people.OfAsync(meeting, ct, invited)));
        if (body.Text.Length == 0)
        {
            return;
        }

        var note = new MeetingNote { MeetingId = meeting.Id };
        db.MeetingNotes.Add(note);
        await WriteAsync(meeting, meeting.Title, note, body, ct);
    }

    /// <summary>
    /// The agenda of a meeting being changed, within the caller's transaction; null when it stays as it was. As with every save of the notes
    /// it names the version it started from, and one from an older version is refused.
    /// </summary>
    public async Task<MeetingNote?> ChangeAsync(Meeting meeting, string html, int baseVersion, IReadOnlyCollection<Guid> invited, string title, CancellationToken ct)
    {
        await writer.RequireAsync(meeting.Id, ct);
        await writer.LockAsync(meeting, ct);
        var note = await db.MeetingNotes.FirstOrDefaultAsync(n => n.MeetingId == meeting.Id, ct);
        if ((note?.Version ?? 0) != baseVersion)
        {
            throw AppException.Conflict("note_changed");
        }

        var body = Fits(MessageContent.FromNoteHtml(html, await people.OfAsync(meeting, ct, invited)));
        if (note is null ? body.Text.Length == 0 : body.Html == note.Html)
        {
            return null;
        }

        if (note is null)
        {
            note = new MeetingNote { MeetingId = meeting.Id };
            db.MeetingNotes.Add(note);
        }

        await WriteAsync(meeting, title, note, body, ct);
        return note;
    }

    /// <summary>After the commit: the others with the notes open reload them.</summary>
    public Task ChangedAsync(Meeting meeting, MeetingNote note, CancellationToken ct) => writer.ChangedAsync(meeting, note, ct);

    private async Task WriteAsync(Meeting meeting, string title, MeetingNote note, MessageBody body, CancellationToken ct)
    {
        await activity.NoteMentionsAsync(meeting.Id, meeting.ConversationId, title, before: note.Html, after: body.Html, ct);
        note.Html = body.Html;
        note.Text = body.Text;
        note.Version++;
    }

    private static MessageBody Fits(MessageBody body) =>
        body.Text.Length > MessageContent.MaxTextLength || body.Html.Length > MessageContent.MaxHtmlLength ? throw AppException.BadRequest("note_invalid") : body;
}
