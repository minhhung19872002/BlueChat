using System.Text.Json;
using BlueChat.Application.Features.Chat;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Polls;

/// <summary>A poll prepared for a meeting (T-171), as those running it see it.</summary>
public sealed record MeetingPollDraftDto(Guid Id, string Question, IReadOnlyList<string> Options, bool MultipleSelections, bool RecordNames,
    bool ShareResults, Guid? LaunchedMessageId);

public sealed record GetMeetingPollDrafts(Guid MeetingId) : IRequest<IReadOnlyList<MeetingPollDraftDto>>;

public sealed record AddMeetingPollDraft(Guid MeetingId, string Question, IReadOnlyList<string> Options, bool MultipleSelections, bool RecordNames,
    bool ShareResults) : IRequest<MeetingPollDraftDto>;

public sealed record DeleteMeetingPollDraft(Guid MeetingId, Guid DraftId) : IRequest;

/// <summary>Sends the prepared poll into the meeting's chat (once), as the one launching it.</summary>
public sealed record LaunchMeetingPollDraft(Guid MeetingId, Guid DraftId) : IRequest<MeetingPollDraftDto>;

public sealed class AddMeetingPollDraftValidator : AbstractValidator<AddMeetingPollDraft>
{
    public AddMeetingPollDraftValidator() => PollRules.Validate(this, request => request.Question, request => request.Options);
}

/// <summary>Prepared polls belong to those who run the meeting: the organiser and co-organisers (as Teams' "Forms" polls).</summary>
public sealed class MeetingPollDrafts(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access)
{
    /// <summary>At most this many prepared polls per meeting (BlueChat's bound).</summary>
    public const int MaxDrafts = 50;

    public async Task<Meeting> RequireRunnerAsync(Guid meetingId, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(meetingId, ct);
        return Organizers.Includes(meeting, currentUser.UserId) ? meeting : throw AppException.Forbidden("meeting_organizer_only");
    }

    public static MeetingPollDraftDto ToDto(MeetingPollDraft draft) => new(draft.Id, draft.Question,
        JsonSerializer.Deserialize<List<string>>(draft.Options) ?? [], draft.MultipleSelections, draft.RecordNames, draft.ShareResults, draft.LaunchedMessageId);

    public Task<List<MeetingPollDraft>> OfAsync(Guid meetingId, CancellationToken ct) =>
        db.MeetingPollDrafts.Where(d => d.MeetingId == meetingId).OrderBy(d => d.CreatedAt).ThenBy(d => d.Id).ToListAsync(ct);
}

public sealed class GetMeetingPollDraftsHandler(MeetingPollDrafts drafts) : IRequestHandler<GetMeetingPollDrafts, IReadOnlyList<MeetingPollDraftDto>>
{
    public async Task<IReadOnlyList<MeetingPollDraftDto>> Handle(GetMeetingPollDrafts request, CancellationToken ct)
    {
        var meeting = await drafts.RequireRunnerAsync(request.MeetingId, ct);
        return (await drafts.OfAsync(meeting.Id, ct)).Select(MeetingPollDrafts.ToDto).ToList();
    }
}

public sealed class AddMeetingPollDraftHandler(BlueChatDbContext db, MeetingPollDrafts drafts) : IRequestHandler<AddMeetingPollDraft, MeetingPollDraftDto>
{
    public async Task<MeetingPollDraftDto> Handle(AddMeetingPollDraft request, CancellationToken ct)
    {
        var meeting = await drafts.RequireRunnerAsync(request.MeetingId, ct);
        if (await db.MeetingPollDrafts.CountAsync(d => d.MeetingId == meeting.Id, ct) >= MeetingPollDrafts.MaxDrafts)
        {
            throw AppException.Conflict("poll_drafts_full");
        }

        var draft = new MeetingPollDraft
        {
            MeetingId = meeting.Id, Question = request.Question.Trim(), Options = JsonSerializer.Serialize(request.Options.Select(o => o.Trim()).ToList()),
            MultipleSelections = request.MultipleSelections, RecordNames = request.RecordNames, ShareResults = request.ShareResults,
        };
        db.MeetingPollDrafts.Add(draft);
        await db.SaveChangesAsync(ct);
        return MeetingPollDrafts.ToDto(draft);
    }
}

public sealed class DeleteMeetingPollDraftHandler(BlueChatDbContext db, MeetingPollDrafts drafts, TimeProvider clock) : IRequestHandler<DeleteMeetingPollDraft>
{
    public async Task Handle(DeleteMeetingPollDraft request, CancellationToken ct)
    {
        var meeting = await drafts.RequireRunnerAsync(request.MeetingId, ct);
        var draft = await db.MeetingPollDrafts.FirstOrDefaultAsync(d => d.Id == request.DraftId && d.MeetingId == meeting.Id, ct)
            ?? throw AppException.NotFound("poll_draft_not_found");
        draft.DeletedAt = clock.GetUtcNow(); // rows are never hard-deleted
        await db.SaveChangesAsync(ct);
    }
}

public sealed class LaunchMeetingPollDraftHandler(BlueChatDbContext db, MeetingPollDrafts drafts, IMediator mediator)
    : IRequestHandler<LaunchMeetingPollDraft, MeetingPollDraftDto>
{
    public async Task<MeetingPollDraftDto> Handle(LaunchMeetingPollDraft request, CancellationToken ct)
    {
        var meeting = await drafts.RequireRunnerAsync(request.MeetingId, ct);
        var draft = await db.MeetingPollDrafts.FirstOrDefaultAsync(d => d.Id == request.DraftId && d.MeetingId == meeting.Id, ct)
            ?? throw AppException.NotFound("poll_draft_not_found");
        if (draft.LaunchedMessageId is not null)
        {
            throw AppException.Conflict("poll_draft_launched");
        }

        // Its own message id keeps a second press from posting twice (the client message id is the draft's).
        var dto = MeetingPollDrafts.ToDto(draft);
        var message = await mediator.Send(new CreateChatPoll(meeting.ConversationId, draft.Id, dto.Question, dto.Options, draft.MultipleSelections,
            draft.RecordNames, draft.ShareResults), ct);
        draft.LaunchedMessageId = message.Id;
        await db.SaveChangesAsync(ct);
        return MeetingPollDrafts.ToDto(draft);
    }
}
