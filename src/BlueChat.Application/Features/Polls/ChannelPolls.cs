using BlueChat.Application.Features.Teams;
using FluentValidation;
using MediatR;

namespace BlueChat.Application.Features.Polls;

/// <summary>A poll started as a channel post (T-041): the post's message is the poll, with the channel's rights.</summary>
public sealed record CreateChannelPoll(Guid TeamId, Guid ChannelId, Guid ClientMessageId, string Question, IReadOnlyList<string> Options,
    bool MultipleSelections, bool RecordNames, bool ShareResults, DateTimeOffset? ClosesAt = null) : IRequest<ChannelPostDto>;

public sealed class CreateChannelPollValidator : AbstractValidator<CreateChannelPoll>
{
    public CreateChannelPollValidator(TimeProvider clock)
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
        RuleFor(request => request.ClientMessageId).NotEmpty();
        PollRules.Validate(this, request => request.Question, request => request.Options);
        RuleFor(request => request.ClosesAt).Must(at => PollRules.DeadlineValid(at, clock.GetUtcNow())).WithErrorCode("poll_deadline_invalid");
    }
}

public sealed class CreateChannelPollHandler(ISender mediator, BlueChat.Infrastructure.Policies.IPolicyResolver policies,
    BlueChat.Infrastructure.Identity.ICurrentUser currentUser) : IRequestHandler<CreateChannelPoll, ChannelPostDto>
{
    public async Task<ChannelPostDto> Handle(CreateChannelPoll request, CancellationToken ct)
    {
        await BlueChat.Application.Features.Apps.AppAccess.RequireAsync(policies, currentUser, BlueChat.Infrastructure.Policies.BuiltInApps.Polls, ct);
        return await mediator.Send(new CreateChannelPost(request.TeamId, request.ChannelId, request.ClientMessageId, null, request.Question.Trim(), null,
            Poll: PollRules.Draft(request.Question, request.Options, request.MultipleSelections, request.RecordNames, request.ShareResults,
            request.ClosesAt)), ct);
    }
}
