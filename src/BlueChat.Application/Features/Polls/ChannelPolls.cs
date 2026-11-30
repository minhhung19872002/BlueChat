using BlueChat.Application.Features.Teams;
using FluentValidation;
using MediatR;

namespace BlueChat.Application.Features.Polls;

/// <summary>A poll started as a channel post (T-041): the post's message is the poll, with the channel's rights.</summary>
public sealed record CreateChannelPoll(Guid TeamId, Guid ChannelId, Guid ClientMessageId, string Question, IReadOnlyList<string> Options,
    bool MultipleSelections, bool RecordNames, bool ShareResults) : IRequest<ChannelPostDto>;

public sealed class CreateChannelPollValidator : AbstractValidator<CreateChannelPoll>
{
    public CreateChannelPollValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
        RuleFor(request => request.ClientMessageId).NotEmpty();
        PollRules.Validate(this, request => request.Question, request => request.Options);
    }
}

public sealed class CreateChannelPollHandler(ISender mediator) : IRequestHandler<CreateChannelPoll, ChannelPostDto>
{
    public Task<ChannelPostDto> Handle(CreateChannelPoll request, CancellationToken ct) =>
        mediator.Send(new CreateChannelPost(request.TeamId, request.ChannelId, request.ClientMessageId, null, request.Question.Trim(), null,
            Poll: PollRules.Draft(request.Question, request.Options, request.MultipleSelections, request.RecordNames, request.ShareResults)), ct);
}
