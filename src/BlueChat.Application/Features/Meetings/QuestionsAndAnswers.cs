using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>A question in a meeting's Q&amp;A (T-172) as one of its people sees it.</summary>
public sealed record MeetingQuestionDto(Guid Id, Guid AuthorId, string AuthorName, string Text, QuestionState State, bool Answered, int Votes,
    bool VotedByMe, DateTimeOffset AskedAt, IReadOnlyList<MeetingQuestionReplyDto>? Replies = null, bool Anonymous = false, bool Mine = false,
    IReadOnlyList<QuestionReactionDto>? Reactions = null, bool Archived = false);

/// <summary>An emoji on a question (T-873): how many people chose it and whether I did; who reacted is not shown.</summary>
public sealed record QuestionReactionDto(string Emoji, int Count, bool Mine);

/// <summary>A written answer under a question; "as Organizer" shows no person (AuthorId empty), like a hidden name.</summary>
public sealed record MeetingQuestionReplyDto(Guid Id, Guid AuthorId, string AuthorName, bool AsOrganizer, string Text, DateTimeOffset RepliedAt,
    bool Private = false, bool Anonymous = false, bool Mine = false);

/// <summary>
/// Answer a published question in writing (T-172). Microsoft Learn "Manage Q&amp;A for Teams meetings"
/// (learn.microsoft.com/microsoftteams/manage-qna-for-teams, updated 2026-07-09, read 2026-12-06): moderators "can respond or
/// post either as themselves or as Organizer". Anyone who sees the question may reply; only those running the meeting as Organizer.
/// A question under review is answered privately (T-1021; Microsoft Support "Q&amp;A in Microsoft Teams", read 2026-12-28): "Private replies
/// are only visible to moderators and the attendee who asked the question", who may "respond to private replies"; they "will be deleted if
/// the question is published", "aren't available for anonymous posts", and "Moderators can't privately reply to dismissed questions".
/// <c>Anonymous</c>: "Anonymous comments" on the same page; "a posted question or comment isn't associated with the attendee".
/// </summary>
public sealed record ReplyMeetingQuestion(Guid QuestionId, string Text, bool AsOrganizer, bool Anonymous = false) : IRequest<MeetingQuestionDto>;

public sealed class ReplyMeetingQuestionValidator : AbstractValidator<ReplyMeetingQuestion>
{
    public ReplyMeetingQuestionValidator() => RuleFor(r => r.Text).NotEmpty().MaximumLength(1000);
}

public sealed record GetMeetingQuestions(Guid MeetingId) : IRequest<IReadOnlyList<MeetingQuestionDto>>;

/// <summary>
/// <c>Anonymous</c>: Microsoft Support "Q&amp;A in Microsoft Teams" (read 2026-12-06): with "Anonymous posts" on, "a posted question
/// … isn't associated with the attendee"; "Replies and reactions to anonymous questions aren't anonymous"; moderated anonymous
/// questions are still moderated; turned off, "previous anonymous questions … remain anonymous".
/// </summary>
public sealed record AskMeetingQuestion(Guid MeetingId, string Text, bool Anonymous = false) : IRequest<MeetingQuestionDto>;

public sealed record VoteMeetingQuestion(Guid QuestionId, bool On) : IRequest<MeetingQuestionDto>;

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<QuestionAction>))]
public enum QuestionAction
{
    Publish,
    Dismiss,
    Answered,
    Reopen,

    /// <summary>Out of the feed, into the archived one (T-1021), and back.</summary>
    Archive,
    Unarchive,
}

/// <summary>
/// Every question in the feed goes to the archive (T-1021; Microsoft Support "Q&amp;A in Microsoft Teams", read 2026-12-28: "Archive questions
/// in recurring meetings or events with Q&amp;A to keep the main feed relevant and up to date", "Archive all"). Questions under review stay.
/// </summary>
public sealed record ArchiveMeetingQuestions(Guid MeetingId) : IRequest<IReadOnlyList<MeetingQuestionDto>>;

/// <summary>The organiser moderates (T-172): publish a question waiting for review, dismiss one, mark it answered or not.</summary>
public sealed record ModerateMeetingQuestion(Guid QuestionId, QuestionAction Action) : IRequest<MeetingQuestionDto>;

public sealed class AskMeetingQuestionValidator : AbstractValidator<AskMeetingQuestion>
{
    public AskMeetingQuestionValidator()
    {
        RuleFor(r => r.MeetingId).NotEmpty();
        RuleFor(r => r.Text).NotEmpty().MaximumLength(1000);
    }
}

public sealed class ModerateMeetingQuestionValidator : AbstractValidator<ModerateMeetingQuestion>
{
    public ModerateMeetingQuestionValidator() => RuleFor(r => r.Action).IsInEnum();
}

/// <summary>Q&amp;A rules: who sees what, and the event that tells the meeting's people to look again.</summary>
public sealed class MeetingQuestions(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, IUserEventPublisher events, TimeProvider clock,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies)
{
    /// <summary>Replies kept under one question (BlueChat's bound; Microsoft states none).</summary>
    public const int MaxReplies = 200;

    /// <summary>Who manages the Q&amp;A: those running the meeting, and presenters when the organiser allows it.</summary>
    public async Task<bool> ManagesAsync(Meeting meeting, Guid userId, CancellationToken ct)
    {
        if (Organizers.Includes(meeting, userId))
        {
            return true;
        }

        var options = MeetingOptionsDto.Read(meeting.Options);
        if (!options.QaPresentersManage)
        {
            return false;
        }

        // A role the organiser set during the meeting (made an attendee, say) counts over the options' (BUG-086).
        var setInMeeting = await (from p in db.CallParticipants.AsNoTracking()
                                  join c in db.Calls.AsNoTracking() on p.CallId equals c.Id
                                  where c.ConversationId == meeting.ConversationId && c.State != CallState.Ended && p.UserId == userId && p.RoleSetInMeeting
                                  select p.Role).FirstOrDefaultAsync(ct);
        return (setInMeeting ?? BlueChat.Application.Features.Calls.MeetingRooms.RoleOf(meeting, options, userId)) == CallRole.Presenter;
    }

    /// <summary>With the Q&amp;A turned off, only those who manage it may use it; the questions are kept.</summary>
    public async Task RequireOnAsync(Meeting meeting, CancellationToken ct)
    {
        // The organiser's meeting policy without Q&A (T-620): nobody uses it, also in meetings set up before the policy changed.
        if ((await policies.MeetingAsync(meeting.OrganizerId, ct)).QnAEngagementMode == BlueChat.Infrastructure.Policies.QnAEngagementMode.Disabled)
        {
            throw AppException.Forbidden("meeting_qa_off");
        }

        if (MeetingOptionsDto.Read(meeting.Options).QaOff && !await ManagesAsync(meeting, currentUser.UserId, ct))
        {
            throw AppException.Forbidden("meeting_qa_off");
        }
    }

    public async Task<(MeetingQuestion Question, Meeting Meeting)> RequireAsync(Guid questionId, CancellationToken ct)
    {
        var question = await db.MeetingQuestions.FirstOrDefaultAsync(q => q.Id == questionId, ct) ?? throw AppException.NotFound("question_not_found");
        var meeting = await access.RequireAsync(question.MeetingId, ct);
        await RequireOnAsync(meeting, ct);
        // Waiting for review or dismissed: only its author and the organiser know it exists.
        if (question.State != QuestionState.Published && question.AuthorId != currentUser.UserId && !await ManagesAsync(meeting, currentUser.UserId, ct))
        {
            throw AppException.NotFound("question_not_found");
        }

        // Archived: out of everyone's feed but that of those who manage the Q&A (T-1021).
        if (question.ArchivedAt is not null && !await ManagesAsync(meeting, currentUser.UserId, ct))
        {
            throw AppException.NotFound("question_not_found");
        }

        return (question, meeting);
    }

    /// <summary>Votes, reactions and public replies are for questions in the feed.</summary>
    public static void RequireInFeed(MeetingQuestion question)
    {
        if (question.State != QuestionState.Published)
        {
            throw AppException.Conflict("question_not_published");
        }

        if (question.ArchivedAt is not null)
        {
            throw AppException.Conflict("question_archived");
        }
    }

    public async Task<IReadOnlyList<MeetingQuestionDto>> DtosAsync(Meeting meeting, IReadOnlyList<MeetingQuestion> questions, CancellationToken ct)
    {
        var ids = questions.Select(q => q.Id).ToList();
        var votes = await db.MeetingQuestionVotes.AsNoTracking().Where(v => ids.Contains(v.QuestionId)).Select(v => new { v.QuestionId, v.UserId }).ToListAsync(ct);
        var replies = await db.MeetingQuestionReplies.AsNoTracking().Where(r => ids.Contains(r.QuestionId)).OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
            .ToListAsync(ct);
        var reactions = await db.MeetingQuestionReactions.AsNoTracking().Where(r => ids.Contains(r.QuestionId)).OrderBy(r => r.CreatedAt)
            .Select(r => new { r.QuestionId, r.UserId, r.Emoji }).ToListAsync(ct);
        IReadOnlyList<QuestionReactionDto> Reactions(Guid id) => reactions.Where(r => r.QuestionId == id).GroupBy(r => r.Emoji)
            .Select(g => new QuestionReactionDto(g.Key, g.Count(), g.Any(r => r.UserId == currentUser.UserId))).ToList();
        var authors = questions.Select(q => q.AuthorId).Concat(replies.Select(r => r.AuthorId)).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => authors.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        // The meeting option "hide attendee names" also hides who asked, except from the organiser and the author.
        var hide = MeetingOptionsDto.Read(meeting.Options).HideAttendeeNames && !Organizers.Includes(meeting, currentUser.UserId);
        var manages = await ManagesAsync(meeting, currentUser.UserId, ct);
        // Private replies (T-1021): never under a published question, also when one was being written as it was published.
        bool Seen(MeetingQuestion q, MeetingQuestionReply r) => r.QuestionId == q.Id
            && (!r.Private || (q.State != QuestionState.Published && (manages || q.AuthorId == currentUser.UserId)));
        // Hidden means by id too: an id could be looked up in the directory (BUG-079).
        // A reply by someone running the meeting stays named (they are known to everyone), unless sent "as Organizer".
        MeetingQuestionReplyDto Reply(MeetingQuestionReply r)
        {
            var hidden = r.AsOrganizer || r.Anonymous || (hide && r.AuthorId != currentUser.UserId && !Organizers.Includes(meeting, r.AuthorId));
            return new MeetingQuestionReplyDto(r.Id, hidden ? Guid.Empty : r.AuthorId, hidden ? "" : names.GetValueOrDefault(r.AuthorId, ""), r.AsOrganizer,
                r.Text, r.CreatedAt, r.Private, r.Anonymous, r.AuthorId == currentUser.UserId);
        }

        // An anonymous question shows nobody, to everyone, organisers included; its author is told only that it is theirs.
        bool Hidden(MeetingQuestion q) => q.Anonymous || (hide && q.AuthorId != currentUser.UserId);
        return questions.Select(q => new MeetingQuestionDto(q.Id, Hidden(q) ? Guid.Empty : q.AuthorId,
            Hidden(q) ? "" : names.GetValueOrDefault(q.AuthorId, ""), q.Text, q.State, q.Answered,
            votes.Count(v => v.QuestionId == q.Id), votes.Any(v => v.QuestionId == q.Id && v.UserId == currentUser.UserId), q.CreatedAt,
            replies.Where(r => Seen(q, r)).Take(MaxReplies).Select(Reply).ToList(), q.Anonymous, q.AuthorId == currentUser.UserId,
            Reactions(q.Id), q.ArchivedAt is not null)).ToList();
    }

    public async Task<MeetingQuestionDto> DtoAsync(Meeting meeting, MeetingQuestion question, CancellationToken ct) =>
        (await DtosAsync(meeting, [question], ct))[0];

    /// <summary>Everyone in the meeting's chat refetches the list (what each may see differs, so no question travels in it).</summary>
    public async Task PublishAsync(Meeting meeting, CancellationToken ct)
    {
        var people = await db.ConversationMembers.AsNoTracking().Where(m => m.ConversationId == meeting.ConversationId && m.LeftAt == null)
            .Select(m => m.UserId).ToListAsync(ct);
        var payload = JsonSerializer.SerializeToElement(new { meetingId = meeting.Id }, ValkeyUserEventPublisher.Json);
        var now = clock.GetUtcNow();
        await events.PublishManyAsync(people.Select(userId => new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, userId, "meeting.qa", payload, now))
            .ToList(), ct);
    }
}

/// <summary>
/// The meeting's questions and answers as a CSV file (T-172). Microsoft Learn "Manage Q&amp;A for Teams meetings" (updated 2026-07-09,
/// read 2026-12-07): organizers and co-organizers can "export the event's questions and answers to a CSV file". Every question,
/// pending, dismissed and archived ones included; an anonymous question names nobody, as everywhere else. "The report download includes
/// private replies" (Microsoft Support "Q&amp;A in Microsoft Teams", read 2026-12-28), in a column of their own (T-1021).
/// </summary>
public sealed record ExportMeetingQuestions(Guid MeetingId) : IRequest<string>;

public sealed class ExportMeetingQuestionsHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, MeetingQuestions questions)
    : IRequestHandler<ExportMeetingQuestions, string>
{
    public async Task<string> Handle(ExportMeetingQuestions request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        if (!Organizers.Includes(meeting, currentUser.UserId))
        {
            throw AppException.Forbidden("meeting_organizer_only");
        }

        var list = await db.MeetingQuestions.AsNoTracking().Where(q => q.MeetingId == meeting.Id).OrderBy(q => q.CreatedAt).ThenBy(q => q.Id).ToListAsync(ct);
        var csv = new System.Text.StringBuilder("﻿");
        csv.Append("Question,Asked by,Asked at,State,Answered,Votes,Replies,Private replies,Archived\r\n");
        static string Written(IEnumerable<MeetingQuestionReplyDto> replies) =>
            string.Join(" | ", replies.Select(r => (r.AsOrganizer ? "Organizer" : r.Anonymous ? "Anonymous" : r.AuthorName) + ": " + r.Text));
        foreach (var q in await questions.DtosAsync(meeting, list, ct))
        {
            var replies = (q.Replies ?? []).ToLookup(r => r.Private);
            csv.Append(Calls.CsvCells.Text(q.Text)).Append(',').Append(Calls.CsvCells.Text(q.Anonymous ? "Anonymous" : q.AuthorName)).Append(',')
                .Append(Calls.CsvCells.Time(q.AskedAt)).Append(',').Append(q.State).Append(',').Append(q.Answered ? "Yes" : "No").Append(',')
                .Append(q.Votes.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(',').Append(Calls.CsvCells.Text(Written(replies[false])))
                .Append(',').Append(Calls.CsvCells.Text(Written(replies[true]))).Append(',').Append(q.Archived ? "Yes" : "No").Append("\r\n");
        }

        return csv.ToString();
    }
}

public sealed class GetMeetingQuestionsHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, MeetingQuestions questions)
    : IRequestHandler<GetMeetingQuestions, IReadOnlyList<MeetingQuestionDto>>
{
    public async Task<IReadOnlyList<MeetingQuestionDto>> Handle(GetMeetingQuestions request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        await questions.RequireOnAsync(meeting, ct);
        var me = currentUser.UserId;
        var organizer = await questions.ManagesAsync(meeting, me, ct);
        var list = await db.MeetingQuestions.AsNoTracking().Where(q => q.MeetingId == meeting.Id
                && (organizer || (q.ArchivedAt == null && (q.State == QuestionState.Published || q.AuthorId == me))))
            // The newest 500, oldest first (a flood of old questions cannot hide new ones; BUG-086).
            .OrderByDescending(q => q.CreatedAt).Take(500).OrderBy(q => q.CreatedAt).ToListAsync(ct);
        return await questions.DtosAsync(meeting, list, ct);
    }
}

public sealed class AskMeetingQuestionHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, MeetingQuestions questions)
    : IRequestHandler<AskMeetingQuestion, MeetingQuestionDto>
{
    public async Task<MeetingQuestionDto> Handle(AskMeetingQuestion request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        if (meeting.CancelledAt is not null)
        {
            throw AppException.Conflict("meeting_cancelled");
        }

        await questions.RequireOnAsync(meeting, ct);
        // At most 50 questions per person per meeting, and 2 000 in all (BlueChat's bounds; Microsoft states none; BUG-086).
        if (await db.MeetingQuestions.CountAsync(q => q.MeetingId == meeting.Id && q.AuthorId == currentUser.UserId, ct) >= 50
            || await db.MeetingQuestions.CountAsync(q => q.MeetingId == meeting.Id, ct) >= 2000)
        {
            throw AppException.Conflict("questions_full");
        }

        var options = MeetingOptionsDto.Read(meeting.Options);
        // Questions off (T-657): those who manage the Q&A still post.
        if (options.QaQuestionsOff && !await questions.ManagesAsync(meeting, currentUser.UserId, ct))
        {
            throw AppException.Forbidden("questions_off");
        }

        if (request.Anonymous && !options.QaAnonymousPosts)
        {
            throw AppException.BadRequest("qa_anonymous_off");
        }

        // Moderated Q&A: a question waits for the organiser, except the organiser's own.
        var moderated = options.QaModerated && !Organizers.Includes(meeting, currentUser.UserId);
        var question = new MeetingQuestion
        {
            MeetingId = meeting.Id, AuthorId = currentUser.UserId, Text = request.Text.Trim(),
            State = moderated ? QuestionState.Pending : QuestionState.Published, Anonymous = request.Anonymous,
        };
        db.MeetingQuestions.Add(question);
        await db.SaveChangesAsync(ct);
        await questions.PublishAsync(meeting, ct);
        return await questions.DtoAsync(meeting, question, ct);
    }
}

public sealed class VoteMeetingQuestionHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingQuestions questions, TimeProvider clock)
    : IRequestHandler<VoteMeetingQuestion, MeetingQuestionDto>
{
    public async Task<MeetingQuestionDto> Handle(VoteMeetingQuestion request, CancellationToken ct)
    {
        var (question, meeting) = await questions.RequireAsync(request.QuestionId, ct);
        MeetingQuestions.RequireInFeed(question);
        // Votes and reactions left to those who manage the Q&A (T-874).
        if (MeetingOptionsDto.Read(meeting.Options).QaVotesOff && !await questions.ManagesAsync(meeting, currentUser.UserId, ct))
        {
            throw AppException.Forbidden("question_votes_off");
        }

        var mine = await db.MeetingQuestionVotes.FirstOrDefaultAsync(v => v.QuestionId == question.Id && v.UserId == currentUser.UserId, ct);
        if (request.On && mine is null)
        {
            db.MeetingQuestionVotes.Add(new MeetingQuestionVote { QuestionId = question.Id, UserId = currentUser.UserId });
        }
        else if (!request.On && mine is not null)
        {
            mine.DeletedAt = clock.GetUtcNow(); // rows are never hard-deleted
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error))
        {
            db.ChangeTracker.Clear(); // voted twice at once: one vote
        }

        await questions.PublishAsync(meeting, ct);
        return await questions.DtoAsync(meeting, question, ct);
    }
}

public sealed class ArchiveMeetingQuestionsHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, MeetingQuestions questions,
    TimeProvider clock) : IRequestHandler<ArchiveMeetingQuestions, IReadOnlyList<MeetingQuestionDto>>
{
    public async Task<IReadOnlyList<MeetingQuestionDto>> Handle(ArchiveMeetingQuestions request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        await questions.RequireOnAsync(meeting, ct);
        if (!await questions.ManagesAsync(meeting, currentUser.UserId, ct))
        {
            throw AppException.Forbidden("meeting_organizer_only");
        }

        var feed = await db.MeetingQuestions.Where(q => q.MeetingId == meeting.Id && q.State == QuestionState.Published && q.ArchivedAt == null)
            .OrderBy(q => q.CreatedAt).ToListAsync(ct);
        var now = clock.GetUtcNow();
        foreach (var question in feed)
        {
            question.ArchivedAt = now;
        }

        await db.SaveChangesAsync(ct);
        await questions.PublishAsync(meeting, ct);
        return await questions.DtosAsync(meeting, feed, ct);
    }
}

public sealed class ModerateMeetingQuestionHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingQuestions questions, TimeProvider clock)
    : IRequestHandler<ModerateMeetingQuestion, MeetingQuestionDto>
{
    public async Task<MeetingQuestionDto> Handle(ModerateMeetingQuestion request, CancellationToken ct)
    {
        var (question, meeting) = await questions.RequireAsync(request.QuestionId, ct);
        if (!await questions.ManagesAsync(meeting, currentUser.UserId, ct))
        {
            throw AppException.Forbidden("meeting_organizer_only");
        }

        // An archived question comes back to the feed before anything else is done with it.
        if (question.ArchivedAt is not null && request.Action != QuestionAction.Unarchive)
        {
            throw AppException.Conflict("question_archived");
        }

        switch (request.Action)
        {
            case QuestionAction.Publish:
                question.State = QuestionState.Published;
                // "Private replies will be deleted if the question is published." (rows are never hard-deleted)
                foreach (var reply in await db.MeetingQuestionReplies.Where(r => r.QuestionId == question.Id && r.Private).ToListAsync(ct))
                {
                    reply.DeletedAt = clock.GetUtcNow();
                }

                break;
            case QuestionAction.Archive:
                MeetingQuestions.RequireInFeed(question);
                question.ArchivedAt = clock.GetUtcNow();
                break;
            case QuestionAction.Unarchive:
                question.ArchivedAt = null;
                break;
            case QuestionAction.Dismiss:
                question.State = QuestionState.Dismissed;
                break;
            case QuestionAction.Answered:
                question.Answered = true;
                break;
            case QuestionAction.Reopen:
                question.Answered = false;
                break;
        }

        await db.SaveChangesAsync(ct);
        await questions.PublishAsync(meeting, ct);
        return await questions.DtoAsync(meeting, question, ct);
    }
}

public sealed class ReplyMeetingQuestionHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingQuestions questions)
    : IRequestHandler<ReplyMeetingQuestion, MeetingQuestionDto>
{
    public async Task<MeetingQuestionDto> Handle(ReplyMeetingQuestion request, CancellationToken ct)
    {
        var (question, meeting) = await questions.RequireAsync(request.QuestionId, ct);
        var manages = await questions.ManagesAsync(meeting, currentUser.UserId, ct);
        var isPrivate = question.State == QuestionState.Pending;
        if (!isPrivate)
        {
            MeetingQuestions.RequireInFeed(question);
        }
        else if (question.Anonymous)
        {
            throw AppException.Conflict("question_private_anonymous");
        }
        else if (!manages && !await db.MeetingQuestionReplies.AnyAsync(r => r.QuestionId == question.Id && r.Private && r.AuthorId != currentUser.UserId, ct))
        {
            // The person who asked answers a private reply; they do not start one.
            throw AppException.Conflict("question_not_published");
        }

        if (request.Anonymous && (isPrivate || request.AsOrganizer || !MeetingOptionsDto.Read(meeting.Options).QaAnonymousComments))
        {
            throw AppException.BadRequest("qa_anonymous_comments_off");
        }

        if (request.AsOrganizer && !Organizers.Includes(meeting, currentUser.UserId))
        {
            throw AppException.Forbidden("meeting_organizer_only");
        }

        // Replies off (T-656): those who manage the Q&A still answer.
        if (!isPrivate && !manages && MeetingOptionsDto.Read(meeting.Options).QaRepliesOff)
        {
            throw AppException.Forbidden("question_replies_off");
        }

        if (await db.MeetingQuestionReplies.CountAsync(r => r.QuestionId == question.Id, ct) >= MeetingQuestions.MaxReplies)
        {
            throw AppException.Conflict("question_replies_full");
        }

        db.MeetingQuestionReplies.Add(new MeetingQuestionReply
        {
            QuestionId = question.Id, AuthorId = currentUser.UserId, Text = request.Text.Trim(), AsOrganizer = request.AsOrganizer,
            Private = isPrivate, Anonymous = request.Anonymous,
        });
        await db.SaveChangesAsync(ct);
        await questions.PublishAsync(meeting, ct);
        return await questions.DtoAsync(meeting, question, ct);
    }
}

/// <summary>
/// An emoji on a published question (T-873; Microsoft Support "Manage upcoming events in the Microsoft Teams Events app", read
/// 2026-12-21: attendees "engage with others using upvotes and reactions"). A single Unicode emoji, at most 20 different ones on a question.
/// </summary>
public sealed record ReactMeetingQuestion(Guid QuestionId, string Emoji, bool On) : IRequest<MeetingQuestionDto>;

public sealed class ReactMeetingQuestionValidator : AbstractValidator<ReactMeetingQuestion>
{
    public ReactMeetingQuestionValidator() =>
        RuleFor(request => request.Emoji).NotNull().Must(e => BlueChat.Application.Features.Chat.Emoji.IsSingle(e)).WithErrorCode("emoji_invalid");
}

public sealed class ReactMeetingQuestionHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingQuestions questions, TimeProvider clock)
    : IRequestHandler<ReactMeetingQuestion, MeetingQuestionDto>
{
    public const int MaxEmojis = 20;

    public async Task<MeetingQuestionDto> Handle(ReactMeetingQuestion request, CancellationToken ct)
    {
        var (question, meeting) = await questions.RequireAsync(request.QuestionId, ct);
        MeetingQuestions.RequireInFeed(question);
        // Votes and reactions left to those who manage the Q&A (T-874).
        if (MeetingOptionsDto.Read(meeting.Options).QaVotesOff && !await questions.ManagesAsync(meeting, currentUser.UserId, ct))
        {
            throw AppException.Forbidden("question_votes_off");
        }

        var mine = await db.MeetingQuestionReactions.FirstOrDefaultAsync(r => r.QuestionId == question.Id && r.UserId == currentUser.UserId
            && r.Emoji == request.Emoji, ct);
        if (request.On && mine is null)
        {
            if (await db.MeetingQuestionReactions.Where(r => r.QuestionId == question.Id).Select(r => r.Emoji).Distinct().CountAsync(ct) >= MaxEmojis
                && !await db.MeetingQuestionReactions.AnyAsync(r => r.QuestionId == question.Id && r.Emoji == request.Emoji, ct))
            {
                throw AppException.Conflict("question_reactions_full");
            }

            db.MeetingQuestionReactions.Add(new MeetingQuestionReaction { QuestionId = question.Id, UserId = currentUser.UserId, Emoji = request.Emoji });
        }
        else if (!request.On && mine is not null)
        {
            mine.DeletedAt = clock.GetUtcNow(); // rows are never hard-deleted
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error))
        {
            db.ChangeTracker.Clear(); // the same emoji twice at once: one
        }

        await questions.PublishAsync(meeting, ct);
        return await questions.DtoAsync(meeting, question, ct);
    }
}
