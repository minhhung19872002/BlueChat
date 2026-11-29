using System.Security.Cryptography;
using System.Text;
using FluentValidation;
using MediatR;

namespace BlueChat.Application.Features.Teams;

/// <summary>Posts one message in several channels at once (T-080). Microsoft: "Choose the channels you want to post in";
/// "You can post only in channels where you are a member"; "You can cross-post only in channels where you have permission to
/// post. Channel moderation settings may restrict posting"; the message "is posted to all selected channels"
/// (support.microsoft.com/en-us/teams/teams-channels/cross-post-a-channel-conversation-in-microsoft-teams, read 2026-11-29).
/// Each channel gets its own post with its own replies. Every channel is checked before anything is posted; the limit of 20
/// channels is BlueChat's own (Microsoft does not state one).</summary>
public sealed record CrossPostChannels(Guid ClientMessageId, IReadOnlyList<ChannelRef> Channels, string? Subject, string Text, string? Html)
    : IRequest<IReadOnlyList<ChannelPostDto>>;

public sealed record ChannelRef(Guid TeamId, Guid ChannelId);

public static class CrossPostLimits
{
    public const int MaxChannels = 20;

    /// <summary>The client message id of the copy in one channel: stable, so repeating the whole request makes no new posts.</summary>
    public static Guid CopyId(Guid clientMessageId, Guid channelId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"crosspost:{clientMessageId:N}:{channelId:N}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}

public sealed class CrossPostChannelsValidator : AbstractValidator<CrossPostChannels>
{
    public CrossPostChannelsValidator()
    {
        RuleFor(request => request.ClientMessageId).NotEmpty();
        RuleFor(request => request.Channels).NotNull()
            .Must(channels => channels.Count is >= 2 and <= CrossPostLimits.MaxChannels
                && channels.All(channel => channel.TeamId != Guid.Empty && channel.ChannelId != Guid.Empty)
                && channels.Select(channel => channel.ChannelId).Distinct().Count() == channels.Count)
            .WithErrorCode("crosspost_channels_invalid");
        RuleFor(request => request.Subject)
            .Must(subject => subject is null || (subject.Trim().Length <= ChannelPostLimits.MaxSubject && !subject.Any(char.IsControl)))
            .WithErrorCode("post_subject_invalid");
        ChannelPostValidation.Body(this, request => request.Text, request => request.Html);
    }
}

public sealed class CrossPostChannelsHandler(ChannelPostAccess access, ISender mediator) : IRequestHandler<CrossPostChannels, IReadOnlyList<ChannelPostDto>>
{
    public async Task<IReadOnlyList<ChannelPostDto>> Handle(CrossPostChannels request, CancellationToken ct)
    {
        foreach (var target in request.Channels)
        {
            var (_, channel) = await access.RequireChannelAsync(target.TeamId, target.ChannelId, write: true, ct);
            await access.RequireMayWriteAsync(target.TeamId, channel, reply: false, ct);
        }

        var posts = new List<ChannelPostDto>();
        foreach (var target in request.Channels)
        {
            posts.Add(await mediator.Send(new CreateChannelPost(target.TeamId, target.ChannelId, CrossPostLimits.CopyId(request.ClientMessageId, target.ChannelId),
                request.Subject, request.Text, request.Html), ct));
        }

        return posts;
    }
}
