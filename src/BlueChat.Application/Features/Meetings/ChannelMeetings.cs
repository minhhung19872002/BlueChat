using BlueChat.Application.Features.Calls;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>A meeting started in a channel (T-146, T-142): the post that announces it, the meeting, its room.</summary>
public sealed record ChannelMeetingDto(Guid PostId, Guid MeetingId, string Title, CallDto Call);

/// <summary>
/// "Meet now" in a channel (spec §9.2): a post in the channel announces the meeting and its thread is the meeting's chat;
/// the room opens at once. Everyone who reads the channel may join from the post.
/// </summary>
public sealed record MeetInChannel(Guid TeamId, Guid ChannelId, string? Title, bool Video) : IRequest<ChannelMeetingDto>;

/// <summary>
/// "Meet now" from the replies of a post (T-1030; Microsoft Support "Start an instant meeting in Microsoft Teams", read 2026-12-28: "To keep the
/// context of a specific conversation, choose Reply below any post"): the room opens in that post, its thread is the meeting's chat. A post has one
/// meeting: the one on now is joined, one that ended opens again.
/// </summary>
public sealed record MeetInPost(Guid TeamId, Guid ChannelId, Guid PostId, bool Video) : IRequest<ChannelMeetingDto>;

/// <summary>Joining a channel meeting from its post: the caller becomes a member of the post's thread (the room's chat).</summary>
public sealed record JoinChannelMeeting(Guid TeamId, Guid ChannelId, Guid PostId) : IRequest<ChannelMeetingDto>;

public sealed class MeetInChannelValidator : AbstractValidator<MeetInChannel>
{
    public MeetInChannelValidator() => RuleFor(r => r.Title).MaximumLength(256);
}

public sealed class MeetInChannelHandler(BlueChatDbContext db, ICurrentUser currentUser, IMediator mediator, BlueChat.Infrastructure.Policies.IPolicyResolver policies,
    TimeProvider clock, BlueChat.Infrastructure.Activity.ActivityFeed activity, ChannelPostAccess posts)
    : IRequestHandler<MeetInChannel, ChannelMeetingDto>, IRequestHandler<MeetInPost, ChannelMeetingDto>
{
    private async Task<BlueChat.Infrastructure.Policies.MeetingPolicySettings> RequireMeetNowAsync(CancellationToken ct)
    {
        // Guest access "Meet now in channels" (docs/00 D64).
        if (await policies.GuestAsync(currentUser.UserId, ct) is { AllowMeetNow: false })
        {
            throw AppException.Forbidden("guest_meet_now_disabled");
        }

        var policy = await policies.MeetingAsync(currentUser.UserId, ct);
        if (!policy.AllowMeetNow)
        {
            throw AppException.Forbidden("meet_now_disabled"); // the meeting policy's "Meet now" (T-232)
        }

        return policy;
    }

    public async Task<ChannelMeetingDto> Handle(MeetInPost request, CancellationToken ct)
    {
        var policy = await RequireMeetNowAsync(ct);
        var (_, channel) = await posts.RequireChannelAsync(request.TeamId, request.ChannelId, write: true, ct);
        await posts.RequireMayWriteAsync(request.TeamId, channel, reply: true, ct);
        var post = await posts.RequirePostAsync(request.TeamId, request.ChannelId, request.PostId, ct);
        await posts.RequireMayReplyAsync(channel, post, ct);
        await posts.EnsureMemberAsync(request.PostId, ct);
        var opened = false;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            // Two people at once: the second finds the first one's meeting.
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM chat.conversations WHERE id = {request.PostId} FOR UPDATE", ct);
            var now = clock.GetUtcNow();
            var meeting = await db.Meetings.FirstOrDefaultAsync(m => m.ConversationId == request.PostId, ct);
            if (meeting is null)
            {
                var title = string.IsNullOrWhiteSpace(post.Title) ? channel.Name : post.Title;
                meeting = InstantMeeting(request.PostId, request.ChannelId, title, policy, now);
                db.Meetings.Add(meeting);
                opened = true;
            }
            else if (meeting is { Type: MeetingType.MeetNow, CancelledAt: null }
                && !await db.Calls.AnyAsync(c => c.ConversationId == request.PostId && c.State != CallState.Ended, ct))
            {
                (meeting.StartAt, meeting.EndAt) = (now, now.AddHours(1));
                opened = true;
            }

            if (opened)
            {
                await activity.MeetNowStartedAsync(request.PostId, request.TeamId, request.ChannelId, meeting.Title, ct);
                await db.SaveChangesAsync(ct);
            }

            await transaction.CommitAsync(ct);
            if (opened)
            {
                await activity.PublishAsync(ct);
                var call = await mediator.Send(new StartCall(request.PostId, request.Video), ct);
                return new ChannelMeetingDto(request.PostId, meeting.Id, meeting.Title, call);
            }
        }

        return await mediator.Send(new JoinChannelMeeting(request.TeamId, request.ChannelId, request.PostId), ct);
    }

    private Meeting InstantMeeting(Guid postId, Guid channelId, string title, BlueChat.Infrastructure.Policies.MeetingPolicySettings policy, DateTimeOffset now) => new()
    {
        OrganizerId = currentUser.UserId, Title = title, StartAt = now, EndAt = now.AddHours(1), TimeZone = "UTC", Type = MeetingType.MeetNow, Instant = true,
        ConversationId = postId, ChannelId = channelId, JoinCode = MeetingRules.NewJoinCode(),
        // Nobody joins a channel meeting by passcode (it is joined from its post), so its passcode is never shown.
        PasscodeHash = MeetingRules.HashPasscode(MeetingRules.NewPasscode()), IcsUid = $"{Guid.CreateVersion7():N}@bluechat",
        Options = MeetingOptionsDto.FromPolicy(policy),
    };

    public async Task<ChannelMeetingDto> Handle(MeetInChannel request, CancellationToken ct)
    {
        var policy = await RequireMeetNowAsync(ct);
        var channelName = await db.Channels.AsNoTracking().Where(c => c.Id == request.ChannelId && c.TeamId == request.TeamId).Select(c => c.Name)
            .FirstOrDefaultAsync(ct);
        var title = string.IsNullOrWhiteSpace(request.Title) ? channelName ?? "" : request.Title.Trim();
        // The post goes through the channel's own rules (who may post, moderation, archived team).
        var post = await mediator.Send(new CreateChannelPost(request.TeamId, request.ChannelId, Guid.NewGuid(), null, title, null), ct);
        var meeting = InstantMeeting(post.PostId, request.ChannelId, title, policy, clock.GetUtcNow());
        db.Meetings.Add(meeting);
        await activity.MeetNowStartedAsync(post.PostId, request.TeamId, request.ChannelId, title, ct);
        await db.SaveChangesAsync(ct);
        var call = await mediator.Send(new StartCall(post.PostId, request.Video), ct);
        return new ChannelMeetingDto(post.PostId, meeting.Id, title, call);
    }
}

public sealed class JoinChannelMeetingHandler(BlueChatDbContext db, ChannelPostAccess posts, CallAccess calls, IMediator mediator)
    : IRequestHandler<JoinChannelMeeting, ChannelMeetingDto>
{
    public async Task<ChannelMeetingDto> Handle(JoinChannelMeeting request, CancellationToken ct)
    {
        await posts.RequireChannelAsync(request.TeamId, request.ChannelId, write: false, ct);
        await posts.RequirePostAsync(request.TeamId, request.ChannelId, request.PostId, ct);
        var meeting = await db.Meetings.AsNoTracking().FirstOrDefaultAsync(m => m.ConversationId == request.PostId, ct)
            ?? throw AppException.NotFound("meeting_not_found");
        if (meeting.CancelledAt is not null)
        {
            throw AppException.Conflict("meeting_cancelled");
        }

        var call = await db.Calls.AsNoTracking().FirstOrDefaultAsync(c => c.ConversationId == request.PostId && c.State != CallState.Ended, ct);
        // "Meet now" ends with its room; a scheduled channel meeting's room opens with whoever joins first (docs/00 D49).
        if (call is null && meeting.Type == MeetingType.MeetNow)
        {
            throw AppException.Conflict("call_ended");
        }

        await posts.EnsureMemberAsync(request.PostId, ct);
        var dto = call is null ? await mediator.Send(new StartCall(request.PostId, true), ct) : await calls.DtoAsync(call, ct);
        return new ChannelMeetingDto(request.PostId, meeting.Id, meeting.Title, dto);
    }
}
