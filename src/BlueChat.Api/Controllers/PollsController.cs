using BlueChat.Api.Web;
using BlueChat.Application.Features.Chat;
using BlueChat.Application.Features.Polls;
using BlueChat.Application.Features.Teams;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Polls in chats and channels (T-041).</summary>
[ApiController]
[Route("api/v1")]
[SelfGuarded("Creating checks the chat or channel rights; reading and voting need the poll's message to be readable (handlers).")]
public sealed class PollsController(IMediator mediator) : ControllerBase
{
    public sealed record PollBody(Guid ClientMessageId, string Question, IReadOnlyList<string> Options, bool MultipleSelections = false, bool RecordNames = false,
        bool ShareResults = true, DateTimeOffset? ClosesAt = null);

    public sealed record VoteBody(IReadOnlyList<int> Choices);

    [HttpPost("chats/{conversationId:guid}/polls")]
    public async Task<ApiResponse<MessageDto>> CreateInChat(Guid conversationId, PollBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateChatPoll(conversationId, body.ClientMessageId, body.Question ?? "", body.Options ?? [], body.MultipleSelections,
            body.RecordNames, body.ShareResults, body.ClosesAt), ct));

    [HttpPost("teams/{teamId:guid}/channels/{channelId:guid}/polls")]
    public async Task<ApiResponse<ChannelPostDto>> CreateInChannel(Guid teamId, Guid channelId, PollBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateChannelPoll(teamId, channelId, body.ClientMessageId, body.Question ?? "", body.Options ?? [], body.MultipleSelections,
            body.RecordNames, body.ShareResults, body.ClosesAt), ct));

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
