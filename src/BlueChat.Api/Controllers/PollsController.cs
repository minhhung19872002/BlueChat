using BlueChat.Api.Web;
using BlueChat.Application.Features.Chat;
using BlueChat.Application.Features.Polls;
using BlueChat.Application.Features.Teams;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Polls (T-041) and praise (T-537) in chats and channels.</summary>
[ApiController]
[Route("api/v1")]
[SelfGuarded("Creating checks the chat or channel rights; reading and voting need the poll's message to be readable (handlers).")]
public sealed class PollsController(IMediator mediator) : ControllerBase
{
    public sealed record PollBody(Guid ClientMessageId, string Question, IReadOnlyList<string> Options, bool MultipleSelections = false, bool RecordNames = false,
        bool ShareResults = true, DateTimeOffset? ClosesAt = null);

    public sealed record VoteBody(IReadOnlyList<int> Choices);

    public sealed record PraiseBody(Guid ClientMessageId, string Badge, IReadOnlyList<Guid> RecipientIds, string? Note);

    /// <summary>Praise in a chat (T-537): a card with the badge, the people it is for and an optional note.</summary>
    [HttpPost("chats/{conversationId:guid}/praise")]
    public async Task<ApiResponse<PraiseDto>> PraiseInChat(Guid conversationId, PraiseBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SendPraise(body.ClientMessageId, conversationId, null, null, body.Badge ?? "", body.RecipientIds ?? [], body.Note), ct));

    /// <summary>Praise as a new post in a channel (T-537).</summary>
    [HttpPost("teams/{teamId:guid}/channels/{channelId:guid}/praise")]
    public async Task<ApiResponse<PraiseDto>> PraiseInChannel(Guid teamId, Guid channelId, PraiseBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SendPraise(body.ClientMessageId, null, teamId, channelId, body.Badge ?? "", body.RecipientIds ?? [], body.Note), ct));

    /// <summary>Praise I sent and got over the last six months (T-537).</summary>
    [HttpGet("me/praise")]
    public async Task<ApiResponse<IReadOnlyList<PraiseDto>>> PraiseHistory(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetPraiseHistory(), ct));

    [HttpPost("chats/{conversationId:guid}/polls")]
    public async Task<ApiResponse<MessageDto>> CreateInChat(Guid conversationId, PollBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateChatPoll(conversationId, body.ClientMessageId, body.Question ?? "", body.Options ?? [], body.MultipleSelections,
            body.RecordNames, body.ShareResults, body.ClosesAt), ct));

    [HttpPost("teams/{teamId:guid}/channels/{channelId:guid}/polls")]
    public async Task<ApiResponse<ChannelPostDto>> CreateInChannel(Guid teamId, Guid channelId, PollBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateChannelPoll(teamId, channelId, body.ClientMessageId, body.Question ?? "", body.Options ?? [], body.MultipleSelections,
            body.RecordNames, body.ShareResults, body.ClosesAt), ct));

    public sealed record DraftBody(string Question, IReadOnlyList<string> Options, bool MultipleSelections = false, bool RecordNames = false,
        bool ShareResults = true);

    /// <summary>Polls prepared for a meeting (T-171), for those who run it.</summary>
    [HttpGet("meetings/{meetingId:guid}/poll-drafts")]
    public async Task<ApiResponse<IReadOnlyList<MeetingPollDraftDto>>> Drafts(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMeetingPollDrafts(meetingId), ct));

    [HttpPost("meetings/{meetingId:guid}/poll-drafts")]
    public async Task<ApiResponse<MeetingPollDraftDto>> AddDraft(Guid meetingId, DraftBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AddMeetingPollDraft(meetingId, body.Question ?? "", body.Options ?? [], body.MultipleSelections, body.RecordNames,
            body.ShareResults), ct));

    [HttpDelete("meetings/{meetingId:guid}/poll-drafts/{draftId:guid}")]
    public async Task<ApiResponse<bool>> DeleteDraft(Guid meetingId, Guid draftId, CancellationToken ct)
    {
        await mediator.Send(new DeleteMeetingPollDraft(meetingId, draftId), ct);
        return ApiResponse.Ok(true);
    }

    [HttpPost("meetings/{meetingId:guid}/poll-drafts/{draftId:guid}/launch")]
    public async Task<ApiResponse<MeetingPollDraftDto>> LaunchDraft(Guid meetingId, Guid draftId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new LaunchMeetingPollDraft(meetingId, draftId), ct));

    [HttpGet("polls/{pollId:guid}")]
    public async Task<ApiResponse<PollResultsDto>> Results(Guid pollId, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetPollResults(pollId), ct));

    [HttpPut("polls/{pollId:guid}/vote")]
    public async Task<ApiResponse<PollResultsDto>> Vote(Guid pollId, VoteBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new VotePoll(pollId, body.Choices ?? []), ct));

    /// <summary>The results as CSV, for the poll's creator (T-041).</summary>
    [HttpGet("polls/{pollId:guid}/export")]
    public async Task<IActionResult> Export(Guid pollId, CancellationToken ct) =>
        File(System.Text.Encoding.UTF8.GetBytes(await mediator.Send(new ExportPollResults(pollId), ct)), "text/csv; charset=utf-8", "poll-results.csv");

    [HttpPost("polls/{pollId:guid}/close")]
    public async Task<ApiResponse<PollResultsDto>> Close(Guid pollId, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new ClosePoll(pollId), ct));
}
