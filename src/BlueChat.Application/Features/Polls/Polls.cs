using System.Text.Json;
using BlueChat.Application.Features.Chat;
using BlueChat.Application.Features.Search;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Polls;

/// <summary>Polls in chats and channels (T-041, docs/00 D30). Microsoft Support "Create a poll in Microsoft Teams" (read
/// 2026-11-30): a question and at least two answers, up to 10; "Multiple selections"; "Record names of respondents" (only
/// the creator "can see the respondent names and individual responses"); "Share aggregated results with respondents".</summary>
public static class PollRules
{
    public const int MinOptions = 2;
    public const int MaxOptions = 10;
    public const int MaxQuestion = 500;
    public const int MaxOption = 200;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void Validate<T>(AbstractValidator<T> validator, Func<T, string> question, Func<T, IReadOnlyList<string>> options)
    {
        validator.RuleFor(request => question(request)).NotNull().Must(text => text.Trim().Length is > 0 and <= MaxQuestion).WithErrorCode("poll_invalid");
        validator.RuleFor(request => options(request)).NotNull()
            .Must(list => list.Count is >= MinOptions and <= MaxOptions && list.All(option => option is not null && option.Trim().Length is > 0 and <= MaxOption)
                && list.Select(option => option.Trim().ToLowerInvariant()).Distinct().Count() == list.Count)
            .WithErrorCode("poll_invalid");
    }

    public static PollDraft Draft(string question, IReadOnlyList<string> options, bool multiple, bool recordNames, bool shareResults,
        DateTimeOffset? closesAt = null) =>
        new(question.Trim(), options.Select(option => option.Trim()).ToList(), multiple, recordNames, shareResults, closesAt?.ToUniversalTime());

    /// <summary>A deadline, when given, lies ahead and within a year (BlueChat's bound).</summary>
    public static bool DeadlineValid(DateTimeOffset? closesAt, DateTimeOffset now) =>
        closesAt is null || (closesAt > now && closesAt <= now.AddYears(1));

    /// <summary>Closed by its creator or past its deadline.</summary>
    public static bool IsClosed(Poll poll, DateTimeOffset now) => poll.ClosedAt is not null || poll.ClosesAt <= now;
}

/// <summary>A poll sent in a chat; the message's text is its question.</summary>
public sealed record CreateChatPoll(Guid ConversationId, Guid ClientMessageId, string Question, IReadOnlyList<string> Options, bool MultipleSelections,
    bool RecordNames, bool ShareResults, DateTimeOffset? ClosesAt = null) : IRequest<MessageDto>;

public sealed class CreateChatPollValidator : AbstractValidator<CreateChatPoll>
{
    public CreateChatPollValidator(TimeProvider clock)
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.ClientMessageId).NotEmpty();
        PollRules.Validate(this, request => request.Question, request => request.Options);
        RuleFor(request => request.ClosesAt).Must(at => PollRules.DeadlineValid(at, clock.GetUtcNow())).WithErrorCode("poll_deadline_invalid");
    }
}

public sealed class CreateChatPollHandler(IMessageStore store, BlueChatDbContext db, BlueChat.Infrastructure.Policies.IPolicyResolver policies,
    BlueChat.Infrastructure.Identity.ICurrentUser currentUser) : IRequestHandler<CreateChatPoll, MessageDto>
{
    public async Task<MessageDto> Handle(CreateChatPoll request, CancellationToken ct)
    {
        await BlueChat.Application.Features.Apps.AppAccess.RequireAsync(policies, currentUser, BlueChat.Infrastructure.Policies.BuiltInApps.Polls, ct);
        // Channel posts take their polls through the channel route (and its rights).
        if (await db.Conversations.AnyAsync(conversation => conversation.Id == request.ConversationId && conversation.Type == ConversationType.ChannelThread, ct))
        {
            throw AppException.NotFound("conversation_not_found");
        }

        return SendMessageHandler.ToDto(await store.StoreAsync(new StoreMessageRequest(request.ConversationId, request.ClientMessageId, request.Question.Trim(),
            MessageImportance.Normal, Poll: PollRules.Draft(request.Question, request.Options, request.MultipleSelections, request.RecordNames, request.ShareResults,
            request.ClosesAt)), ct));
    }
}

/// <summary>Results as the caller may see them. Counts: the creator always; respondents when the creator shares them.
/// Voters with their choices: the creator only, and only when names are recorded.</summary>
public sealed record PollResultsDto(Guid PollId, bool Closed, bool IsCreator, IReadOnlyList<int> MyChoices, int Responses,
    IReadOnlyDictionary<int, int>? Counts, IReadOnlyList<PollVoterDto>? Voters, DateTimeOffset? ClosesAt = null);

/// <summary>The results as a CSV file for the poll's creator (T-041): counts per answer, and who chose what when names are recorded.</summary>
public sealed record ExportPollResults(Guid PollId) : IRequest<string>;

public sealed record PollVoterDto(Guid UserId, string? DisplayName, IReadOnlyList<int> Choices);

public sealed record GetPollResults(Guid PollId) : IRequest<PollResultsDto>;

/// <summary>Sets the caller's choice (replacing an earlier one) while the poll is open.</summary>
public sealed record VotePoll(Guid PollId, IReadOnlyList<int> Choices) : IRequest<PollResultsDto>;

/// <summary>The creator closes the poll: no more votes; results stay.</summary>
public sealed record ClosePoll(Guid PollId) : IRequest<PollResultsDto>;

public sealed class VotePollValidator : AbstractValidator<VotePoll>
{
    public VotePollValidator()
    {
        RuleFor(request => request.PollId).NotEmpty();
        RuleFor(request => request.Choices).NotNull().Must(choices => choices.Count is > 0 and <= PollRules.MaxOptions && choices.Distinct().Count() == choices.Count)
            .WithErrorCode("poll_vote_invalid");
    }
}

public sealed class GetPollResultsValidator : AbstractValidator<GetPollResults>
{
    public GetPollResultsValidator() => RuleFor(request => request.PollId).NotEmpty();
}

public sealed class ClosePollValidator : AbstractValidator<ClosePoll>
{
    public ClosePollValidator() => RuleFor(request => request.PollId).NotEmpty();
}

/// <summary>A poll the caller may read (its message, by the one reading rule), and telling its readers of changes.</summary>
public sealed class PollAccess(BlueChatDbContext db, ICurrentUser currentUser, IUserEventPublisher events, TimeProvider clock,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies)
{
    public async Task<Poll> RequireAsync(Guid pollId, bool tracked, CancellationToken ct)
    {
        var polls = tracked ? db.Polls : db.Polls.AsNoTracking();
        var readable = MessageReading.Readable(db, currentUser.UserId);
        if (await polls.FirstOrDefaultAsync(poll => poll.Id == pollId && readable.Any(message => message.Id == poll.MessageId), ct) is { } poll)
        {
            return poll;
        }

        // A town hall's attendee reads none of its chat, but its polls are theirs too (T-811).
        var held = await polls.FirstOrDefaultAsync(item => item.Id == pollId
            && db.Messages.Any(message => message.Id == item.MessageId && message.DeletedAt == null), ct);
        return held is not null && await TownHallPolls.AudienceMayAsync(db, policies, clock, held.ConversationId, currentUser.UserId, ct)
            ? held
            : throw AppException.NotFound("poll_not_found");
    }

    public async Task<PollResultsDto> ResultsAsync(Poll poll, CancellationToken ct)
    {
        var votes = await db.PollVotes.AsNoTracking().Where(vote => vote.PollId == poll.Id).ToListAsync(ct);
        var parsed = votes.Select(vote => (vote.UserId, Choices: JsonSerializer.Deserialize<List<int>>(vote.Choices) ?? [])).ToList();
        var mine = parsed.FirstOrDefault(vote => vote.UserId == currentUser.UserId).Choices ?? [];
        var creator = poll.CreatedBy == currentUser.UserId;
        var counts = creator || (poll.ShareResults && mine.Count > 0)
            ? parsed.SelectMany(vote => vote.Choices).GroupBy(choice => choice).ToDictionary(group => group.Key, group => group.Count())
            : null;
        List<PollVoterDto>? voters = null;
        if (creator && poll.RecordNames)
        {
            var ids = parsed.Select(vote => vote.UserId).ToList();
            var names = await db.Users.AsNoTracking().Where(user => ids.Contains(user.Id)).ToDictionaryAsync(user => user.Id, user => user.DisplayName, ct);
            voters = parsed.Select(vote => new PollVoterDto(vote.UserId, names.GetValueOrDefault(vote.UserId), vote.Choices)).ToList();
        }

        return new PollResultsDto(poll.Id, PollRules.IsClosed(poll, clock.GetUtcNow()), creator, mine, parsed.Count, counts, voters, poll.ClosesAt);
    }

    /// <summary>"poll.changed" to everyone who reads the poll's message: they reload its results.</summary>
    public async Task PublishAsync(Poll poll, CancellationToken ct)
    {
        var conversation = await db.Conversations.AsNoTracking().SingleAsync(item => item.Id == poll.ConversationId, ct);
        var recipients = conversation.ChannelId is { } channelId && await db.Channels.AsNoTracking().FirstOrDefaultAsync(item => item.Id == channelId, ct) is { } channel
            ? await ChannelReaders.UserIds(db, channel).Distinct().ToListAsync(ct)
            : await db.ConversationMembers.Where(member => member.ConversationId == conversation.Id && member.LeftAt == null).Select(member => member.UserId).ToListAsync(ct);
        var payload = JsonSerializer.SerializeToElement(new { pollId = poll.Id, conversationId = poll.ConversationId, messageId = poll.MessageId });
        var now = clock.GetUtcNow();
        await events.PublishManyAsync(recipients.Select(user => new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, user, "poll.changed", payload, now)).ToList(), ct);
    }
}

public sealed class GetPollResultsHandler(PollAccess access) : IRequestHandler<GetPollResults, PollResultsDto>
{
    public async Task<PollResultsDto> Handle(GetPollResults request, CancellationToken ct) =>
        await access.ResultsAsync(await access.RequireAsync(request.PollId, tracked: false, ct), ct);
}

public sealed class VotePollHandler(BlueChatDbContext db, ICurrentUser currentUser, PollAccess access, TimeProvider clock) : IRequestHandler<VotePoll, PollResultsDto>
{
    public async Task<PollResultsDto> Handle(VotePoll request, CancellationToken ct)
    {
        var poll = await access.RequireAsync(request.PollId, tracked: false, ct);
        if (PollRules.IsClosed(poll, clock.GetUtcNow()))
        {
            throw AppException.Conflict("poll_closed");
        }

        var options = (JsonSerializer.Deserialize<List<PollOption>>(poll.Options, PollRules.Json) ?? []).Select(option => option.Id).ToHashSet();
        if (request.Choices.Any(choice => !options.Contains(choice)) || (!poll.MultipleSelections && request.Choices.Count > 1))
        {
            throw AppException.BadRequest("poll_vote_invalid");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, poll.Id, "poll-vote", ct);
        var vote = await db.PollVotes.FirstOrDefaultAsync(item => item.PollId == poll.Id && item.UserId == currentUser.UserId, ct);
        var choices = JsonSerializer.Serialize(request.Choices.Order().ToList());
        if (vote is null)
        {
            db.PollVotes.Add(new PollVote { PollId = poll.Id, UserId = currentUser.UserId, Choices = choices });
        }
        else
        {
            vote.Choices = choices;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await access.PublishAsync(poll, ct);
        return await access.ResultsAsync(poll, ct);
    }
}

public sealed class ClosePollHandler(BlueChatDbContext db, ICurrentUser currentUser, PollAccess access, TimeProvider clock) : IRequestHandler<ClosePoll, PollResultsDto>
{
    public async Task<PollResultsDto> Handle(ClosePoll request, CancellationToken ct)
    {
        var poll = await access.RequireAsync(request.PollId, tracked: true, ct);
        if (poll.CreatedBy != currentUser.UserId)
        {
            throw AppException.Forbidden("poll_not_creator");
        }

        poll.ClosedAt ??= clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await access.PublishAsync(poll, ct);
        return await access.ResultsAsync(poll, ct);
    }
}

public sealed class ExportPollResultsHandler(ICurrentUser currentUser, PollAccess access) : IRequestHandler<ExportPollResults, string>
{
    public async Task<string> Handle(ExportPollResults request, CancellationToken ct)
    {
        var poll = await access.RequireAsync(request.PollId, tracked: false, ct);
        if (poll.CreatedBy != currentUser.UserId)
        {
            throw AppException.Forbidden("poll_not_creator");
        }

        var results = await access.ResultsAsync(poll, ct);
        var options = JsonSerializer.Deserialize<List<PollOption>>(poll.Options, PollRules.Json) ?? [];
        var csv = new System.Text.StringBuilder("\uFEFF");
        csv.Append(CsvCells.Text(poll.Question)).Append("\r\n");
        csv.Append("answer,votes\r\n");
        foreach (var option in options)
        {
            csv.Append(CsvCells.Text(option.Text)).Append(',').Append(results.Counts?.GetValueOrDefault(option.Id) ?? 0).Append("\r\n");
        }

        if (results.Voters is { Count: > 0 } voters)
        {
            csv.Append("\r\nperson,answers\r\n");
            foreach (var voter in voters.OrderBy(v => v.DisplayName, StringComparer.CurrentCulture))
            {
                var chosen = string.Join("; ", voter.Choices.Select(id => options.FirstOrDefault(o => o.Id == id)?.Text ?? ""));
                csv.Append(CsvCells.Text(voter.DisplayName)).Append(',').Append(CsvCells.Text(chosen)).Append("\r\n");
            }
        }

        return csv.ToString();
    }
}

