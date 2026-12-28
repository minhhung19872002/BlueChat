using BlueChat.Api.Web;
using BlueChat.Application.Features.Chat;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

[ApiController]
[Route("api/v1/teams")]
[SelfGuarded("Every operation checks the caller's team membership and role in the team handlers; an organisation's application token reaches only GET of one post message (Channel.Messages.Read.All) the reads of teams, channels and members (Team.Read.All), and with Team.Manage.All creating teams and channels, team settings, archiving and members, as an owner of every team (TeamAccess), by its organisation-wide role (OrganisationApps).")]
public sealed class TeamsController(IMediator mediator) : ControllerBase
{
    /// <summary>The caller's teams; for an organisation's application with Team.Read.All, every team of the organisation.</summary>
    [HttpGet]
    public async Task<IActionResult> Mine(CancellationToken ct) => OrganisationApps.IsApp(User)
        ? Ok(ApiResponse.Ok(await mediator.Send(new GetOrganisationTeams(), ct)))
        : Ok(ApiResponse.Ok(await mediator.Send(new GetMyTeams(), ct)));

    /// <summary>Analytics across my teams for the last <c>days</c> (7, 30 or 90; T-593): people, active people and guests, posts, replies.</summary>
    [HttpGet("analytics")]
    public async Task<ApiResponse<IReadOnlyList<TeamAnalyticsRowDto>>> Analytics([FromQuery] int days = 30, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new GetTeamsAnalytics(days), ct));

    /// <summary>One team's analytics (T-593): users, active people, posts, replies, mentions, reactions, meetings, and each channel I read.</summary>
    [HttpGet("{teamId:guid}/analytics")]
    public async Task<ApiResponse<TeamAnalyticsDto>> TeamAnalytics(Guid teamId, [FromQuery] int days = 30, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new GetTeamAnalytics(teamId, days), ct));

    [HttpPost]
    public async Task<IActionResult> Create(CreateTeamRequest request, CancellationToken ct) => OrganisationApps.IsApp(User)
        ? Ok(ApiResponse.Ok(await mediator.Send(new CreateOrganisationTeam(request.OwnerId ?? Guid.Empty, request.Name, request.Description,
            request.Visibility ?? TeamVisibility.Private, request.FirstChannelName, request.MemberIds, request.TemplateId), ct)))
        : Ok(ApiResponse.Ok(await mediator.Send(new CreateTeam(request.Name, request.Description,
            request.Visibility ?? TeamVisibility.Private, request.FirstChannelName, request.MemberIds, request.TemplateId, request.LabelId), ct)));

    [HttpPut("order")]
    public async Task<ApiResponse<object>> ReorderTeams(OrderRequest request, CancellationToken ct)
    {
        await mediator.Send(new ReorderMyTeams(request.Ids ?? []), ct);
        return ApiResponse.Ok<object>(new { ordered = true });
    }

    [HttpPut("pinned-channels/order")]
    public async Task<ApiResponse<object>> ReorderPinned(OrderRequest request, CancellationToken ct)
    {
        await mediator.Send(new ReorderPinnedChannels(request.Ids ?? []), ct);
        return ApiResponse.Ok<object>(new { ordered = true });
    }

    /// <summary>Puts a channel the caller reads into one of their chat list sections, or (null) takes it out (T-014).</summary>
    /// <summary>The channel calendar (T-547): the channel's meetings that overlap [from, to) (at most 62 days); not for private channels.</summary>
    [HttpGet("{teamId:guid}/channels/{channelId:guid}/meetings")]
    public async Task<ApiResponse<IReadOnlyList<BlueChat.Application.Features.Meetings.MeetingDto>>> ChannelMeetings(Guid teamId, Guid channelId,
        [FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Meetings.GetChannelMeetings(teamId, channelId, from, to), ct));

    [HttpPut("{teamId:guid}/channels/{channelId:guid}/section")]
    public async Task<ApiResponse<IReadOnlyList<ChatSectionDto>>> MoveChannelToSection(Guid teamId, Guid channelId, MoveToSectionRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new MoveChatToSection(channelId, request.SectionId, Channel: true), ct));

    [HttpPut("{teamId:guid}/channels/{channelId:guid}/preference")]
    public async Task<ApiResponse<ChannelDto>> ChannelPreference(Guid teamId, Guid channelId, ChannelPreferenceRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetChannelPreference(teamId, channelId, request.Hidden, request.Pinned, request.NotifyNewPosts,
            request.NotifyBanner, request.IncludeThreadReplies, request.Muted, request.NotifyTagMentions, request.FollowNewPosts), ct));

    [HttpPut("{teamId:guid}/channels/{channelId:guid}/posts/{postId:guid}/follow")]
    public async Task<ApiResponse<object>> FollowPost(Guid teamId, Guid channelId, Guid postId, CancellationToken ct)
    {
        await mediator.Send(new FollowChannelPost(teamId, channelId, postId, true), ct);
        return ApiResponse.Ok<object>(new { following = true });
    }

    [HttpDelete("{teamId:guid}/channels/{channelId:guid}/posts/{postId:guid}/follow")]
    public async Task<ApiResponse<object>> UnfollowPost(Guid teamId, Guid channelId, Guid postId, CancellationToken ct)
    {
        await mediator.Send(new FollowChannelPost(teamId, channelId, postId, false), ct);
        return ApiResponse.Ok<object>(new { following = false });
    }

    /// <summary>The channels one's own post is in (T-080).</summary>
    [HttpGet("{teamId:guid}/channels/{channelId:guid}/posts/{postId:guid}/channels")]
    public async Task<ApiResponse<IReadOnlyList<ChannelRef>>> CrossPostChannels(Guid teamId, Guid channelId, Guid postId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetCrossPostChannels(teamId, channelId, postId), ct));

    /// <summary>Adds or removes channels of one's own post, or turns it into a cross-post (T-080).</summary>
    [HttpPut("{teamId:guid}/channels/{channelId:guid}/posts/{postId:guid}/channels")]
    public async Task<ApiResponse<IReadOnlyList<ChannelRef>>> SetCrossPostChannels(Guid teamId, Guid channelId, Guid postId, CrossPostChannelsRequest request,
        CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetCrossPostChannels(teamId, channelId, postId,
            (request.Channels ?? []).Select(channel => new ChannelRef(channel.TeamId, channel.ChannelId)).ToList()), ct));

    [HttpPost("cross-post")]
    public async Task<ApiResponse<IReadOnlyList<ChannelPostDto>>> CrossPost(CrossPostRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CrossPostChannels(request.ClientMessageId,
            (request.Channels ?? []).Select(channel => new ChannelRef(channel.TeamId, channel.ChannelId)).ToList(), request.Subject, request.Text ?? "", request.Html,
            request.RepliesLimited, request.Importance, request.AnnouncementColor, request.AnnouncementImageId), ct));

    [HttpPost("{teamId:guid}/copy")]
    public async Task<ApiResponse<TeamDto>> Copy(Guid teamId, CopyTeamRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateTeamFromTeam(teamId, request.Name, request.Description, request.Visibility,
            request.CopyChannels ?? true, request.CopySettings ?? true, request.CopyMembers ?? false, request.LabelId), ct));

    [HttpGet("public")]
    public async Task<ApiResponse<IReadOnlyList<PublicTeamDto>>> SearchPublic([FromQuery] string? q, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SearchPublicTeams(q), ct));

    [HttpGet("{teamId:guid}")]
    public async Task<IActionResult> Get(Guid teamId, CancellationToken ct) => OrganisationApps.IsApp(User)
        ? Ok(ApiResponse.Ok(await mediator.Send(new GetOrganisationTeam(teamId), ct)))
        : Ok(ApiResponse.Ok(await mediator.Send(new GetTeam(teamId), ct)));

    [HttpPut("{teamId:guid}")]
    public async Task<ApiResponse<TeamDto>> Update(Guid teamId, UpdateTeamRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new UpdateTeam(teamId, request.Name, request.Description, request.Visibility, request.LabelId), ct));

    [HttpPut("{teamId:guid}/settings")]
    public async Task<ApiResponse<TeamDto>> UpdateSettings(Guid teamId, TeamSettingsRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new UpdateTeamSettings(teamId, request.MembersCanCreateUpdateChannels, request.MembersCanDeleteRestoreChannels,
            request.MembersCanCreatePrivateChannels, request.MembersCanManageTags, request.MembersCanMentionTeam, request.MembersCanMentionChannel,
            request.MembersCanManageTabs, request.GuestsCanCreateUpdateChannels, request.GuestsCanDeleteChannels, request.MembersCanAddRemoveApps,
            request.MembersCanEditMessages, request.MembersCanDeleteMessages, request.GuestsCanManageTags), ct));

    [HttpPut("{teamId:guid}/image")]
    public async Task<ApiResponse<TeamDto>> SetImage(Guid teamId, TeamImageRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetTeamImage(teamId, request.FileId, request.Avatar), ct));

    [HttpGet("{teamId:guid}/image")]
    public async Task<IActionResult> Image(Guid teamId, CancellationToken ct)
    {
        var image = await mediator.Send(new GetTeamImage(teamId), ct);
        Response.RegisterForDisposeAsync(image);
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "private, max-age=86400";
        return File(image.Content, image.ContentType.StartsWith("image/", StringComparison.Ordinal) ? image.ContentType : "application/octet-stream");
    }

    /// <summary>"Renew now" (T-741): owners start the team's lifetime again under the expiration policy.</summary>
    [HttpPost("{teamId:guid}/renew")]
    public async Task<ApiResponse<TeamDto>> Renew(Guid teamId, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new RenewTeam(teamId), ct));

    [HttpPost("{teamId:guid}/archive")]
    public async Task<ApiResponse<TeamDto>> Archive(Guid teamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetTeamArchived(teamId, true), ct));

    [HttpPost("{teamId:guid}/unarchive")]
    public async Task<ApiResponse<TeamDto>> Unarchive(Guid teamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetTeamArchived(teamId, false), ct));

    [HttpDelete("{teamId:guid}")]
    public async Task<ApiResponse<object>> Delete(Guid teamId, CancellationToken ct)
    {
        await mediator.Send(new DeleteTeam(teamId), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }

    [HttpPost("{teamId:guid}/code")]
    public async Task<ApiResponse<TeamDto>> GenerateCode(Guid teamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetTeamCode(teamId, true), ct));

    [HttpDelete("{teamId:guid}/code")]
    public async Task<ApiResponse<TeamDto>> RemoveCode(Guid teamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetTeamCode(teamId, false), ct));

    [HttpPost("join-with-code")]
    public async Task<ApiResponse<TeamCodeJoinDto>> JoinWithCode(TeamCodeRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new JoinTeamWithCode(request.Code ?? ""), ct));

    /// <summary>T-056: what a link to the team shows, and joining (public) or asking to join (private) through it.</summary>
    [HttpGet("{teamId:guid}/link")]
    public async Task<ApiResponse<TeamLinkDto>> Link(Guid teamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetTeamLink(teamId), ct));

    [HttpPost("{teamId:guid}/link/join")]
    public async Task<ApiResponse<TeamCodeJoinDto>> JoinWithLink(Guid teamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new JoinTeamWithLink(teamId), ct));

    [HttpPost("{teamId:guid}/join")]
    public async Task<ApiResponse<TeamDto>> Join(Guid teamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new JoinPublicTeam(teamId), ct));

    [HttpPost("{teamId:guid}/leave")]
    public async Task<ApiResponse<object>> Leave(Guid teamId, CancellationToken ct)
    {
        await mediator.Send(new LeaveTeam(teamId), ct);
        return ApiResponse.Ok<object>(new { left = true });
    }

    [HttpGet("{teamId:guid}/members")]
    public async Task<ApiResponse<IReadOnlyList<TeamMemberDto>>> Members(Guid teamId, CancellationToken ct) =>
        ApiResponse.Ok(OrganisationApps.IsApp(User) ? await mediator.Send(new GetOrganisationTeamMembers(teamId), ct) : await mediator.Send(new GetTeamMembers(teamId), ct));

    [HttpPost("{teamId:guid}/members")]
    public async Task<ApiResponse<IReadOnlyList<TeamMemberDto>>> AddMembers(Guid teamId, AddTeamMembersRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AddTeamMembers(teamId, request.UserIds ?? [], request.Role ?? TeamMemberRole.Member), ct));

    /// <summary>Adds someone outside the organisation by e-mail as a guest (T-240, D85).</summary>
    [HttpPost("{teamId:guid}/guests")]
    public async Task<ApiResponse<IReadOnlyList<TeamMemberDto>>> InviteGuest(Guid teamId, InviteTeamGuestRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new InviteTeamGuest(teamId, request.Email ?? "", request.DisplayName), ct));

    [HttpGet("{teamId:guid}/requests")]
    public async Task<ApiResponse<IReadOnlyList<TeamJoinRequestDto>>> Requests(Guid teamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetTeamJoinRequests(teamId), ct));

    [HttpPost("{teamId:guid}/requests")]
    public async Task<ApiResponse<IReadOnlyList<TeamJoinRequestDto>>> AskToAdd(Guid teamId, AddTeamMembersRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RequestTeamMembers(teamId, request.UserIds ?? []), ct));

    [HttpPost("{teamId:guid}/requests/{userId:guid}/accept")]
    public async Task<ApiResponse<IReadOnlyList<TeamJoinRequestDto>>> Accept(Guid teamId, Guid userId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AnswerTeamJoinRequest(teamId, userId, true), ct));

    [HttpPost("{teamId:guid}/requests/{userId:guid}/deny")]
    public async Task<ApiResponse<IReadOnlyList<TeamJoinRequestDto>>> Deny(Guid teamId, Guid userId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AnswerTeamJoinRequest(teamId, userId, false), ct));

    [HttpPut("{teamId:guid}/members/{userId:guid}")]
    public async Task<ApiResponse<IReadOnlyList<TeamMemberDto>>> ChangeRole(Guid teamId, Guid userId, TeamRoleRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ChangeTeamMemberRole(teamId, userId, request.Role), ct));

    [HttpDelete("{teamId:guid}/members/{userId:guid}")]
    public async Task<ApiResponse<object>> RemoveMember(Guid teamId, Guid userId, CancellationToken ct)
    {
        await mediator.Send(new RemoveTeamMember(teamId, userId), ct);
        return ApiResponse.Ok<object>(new { removed = true });
    }

    [HttpPost("{teamId:guid}/channels")]
    public async Task<ApiResponse<ChannelDto>> CreateChannel(Guid teamId, ChannelRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateChannel(teamId, request.Name, request.Description, request.Type ?? ChannelType.Standard, request.MemberIds,
            request.OwnerId), ct));

    [HttpGet("{teamId:guid}/channels/{channelId:guid}/moderation")]
    public async Task<ApiResponse<ChannelModerationDto>> Moderation(Guid teamId, Guid channelId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChannelModeration(teamId, channelId), ct));

    [HttpPut("{teamId:guid}/channels/{channelId:guid}/moderation")]
    public async Task<ApiResponse<ChannelModerationDto>> SetModeration(Guid teamId, Guid channelId, ChannelModerationRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetChannelModeration(teamId, channelId, request.Enabled, request.EveryoneExceptGuestsCanPost,
            request.MembersCanReply ?? true, request.Moderators ?? [], request.BotsCanPost, request.ConnectorsCanPost, request.MembersCanPin), ct));

    /// <summary>The channel's details pane (T-737): description, people, recent contributors, the newest pinned posts, updates.</summary>
    [HttpGet("{teamId:guid}/channels/{channelId:guid}/details")]
    public async Task<ApiResponse<ChannelDetailsDto>> Details(Guid teamId, Guid channelId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChannelDetails(teamId, channelId), ct));

    /// <summary>The channel's pinned posts, newest pin first, and whether the caller may pin (T-736).</summary>
    [HttpGet("{teamId:guid}/channels/{channelId:guid}/pinned")]
    public async Task<ApiResponse<ChannelPinsDto>> Pinned(Guid teamId, Guid channelId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChannelPins(teamId, channelId), ct));

    public sealed record PinnedBody(bool Pinned);

    public sealed record ArchivedBody(bool Archived);

    public sealed record RecommendedBody(bool Recommended);

    /// <summary>Pins or unpins a post in its channel (T-736).</summary>
    [HttpPut("{teamId:guid}/channels/{channelId:guid}/posts/{postId:guid}/pinned")]
    public async Task<ApiResponse<ChannelPinsDto>> SetPinned(Guid teamId, Guid channelId, Guid postId, PinnedBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetChannelPostPinned(teamId, channelId, postId, body.Pinned), ct));

    [HttpGet("{teamId:guid}/tags")]
    public async Task<ApiResponse<IReadOnlyList<TeamTagDto>>> Tags(Guid teamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetTeamTags(teamId), ct));

    [HttpPost("{teamId:guid}/tags")]
    public async Task<ApiResponse<TeamTagDto>> CreateTag(Guid teamId, TagRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateTeamTag(teamId, request.Name, request.UserIds ?? [], request.Description), ct));

    [HttpPut("{teamId:guid}/tags/{tagId:guid}")]
    public async Task<ApiResponse<TeamTagDto>> UpdateTag(Guid teamId, Guid tagId, TagRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new UpdateTeamTag(teamId, tagId, request.Name, request.UserIds ?? [], request.Description), ct));

    [HttpDelete("{teamId:guid}/tags/{tagId:guid}")]
    public async Task<ApiResponse<object>> DeleteTag(Guid teamId, Guid tagId, CancellationToken ct)
    {
        await mediator.Send(new DeleteTeamTag(teamId, tagId), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }

    /// <summary>What I have written in channels and not sent (T-943).</summary>
    [HttpGet("drafts")]
    public async Task<ApiResponse<IReadOnlyList<ChannelDraftDto>>> Drafts(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMyChannelDrafts(), ct));

    [HttpPut("{teamId:guid}/channels/{channelId:guid}/draft")]
    public async Task<ApiResponse<object>> SaveDraft(Guid teamId, Guid channelId, ChannelDraftRequest request, CancellationToken ct)
    {
        await mediator.Send(new SaveChannelDraft(teamId, channelId, request.PostId, request.Subject, request.Text, request.Html, request.Revision, request.Device,
            request.FileIds, request.AnnouncementColor, request.BannerFileId, request.AlsoIn, request.RepliesLimited, request.Importance), ct);
        return ApiResponse.Ok<object>(new { saved = true });
    }

    /// <summary>The posts and replies I scheduled in channels (T-986) that wait or could not be sent, by send time.</summary>
    [HttpGet("scheduled")]
    public async Task<ApiResponse<IReadOnlyList<ScheduledPostDto>>> Scheduled(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMyScheduledPosts(), ct));

    /// <summary>Schedules a new post, or a reply when <c>postId</c> is given.</summary>
    [HttpPost("{teamId:guid}/channels/{channelId:guid}/scheduled")]
    public async Task<ApiResponse<ScheduledPostDto>> Schedule(Guid teamId, Guid channelId, SchedulePostRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ScheduleChannelPost(teamId, channelId, request.PostId, request.Text ?? "", request.SendAt, request.Html, request.Subject,
            request.AnnouncementColor, request.AnnouncementImageId, request.AttachmentIds, request.AlsoToChannel, request.RepliesLimited, request.Importance), ct));

    /// <summary>Changes the subject, the text and the time; one that could not be sent waits again.</summary>
    [HttpPut("scheduled/{id:guid}")]
    public async Task<ApiResponse<ScheduledPostDto>> UpdateScheduled(Guid id, UpdateScheduledPostRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new UpdateScheduledPost(id, request.Text ?? "", request.SendAt, request.Html, request.Subject), ct));

    [HttpPost("scheduled/{id:guid}/send")]
    public async Task<ApiResponse<object>> SendScheduledNow(Guid id, SendScheduledPostRequest request, CancellationToken ct) =>
        ApiResponse.Ok<object>(new { messageId = await mediator.Send(new SendScheduledPostNow(id, request.DlpOverrideReason), ct) });

    [HttpDelete("scheduled/{id:guid}")]
    public async Task<ApiResponse<object>> DeleteScheduled(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteScheduledPost(id), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }

    [HttpGet("{teamId:guid}/channels/{channelId:guid}/note")]
    public async Task<ApiResponse<ChannelNoteDto>> Note(Guid teamId, Guid channelId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChannelNote(teamId, channelId), ct));

    [HttpPut("{teamId:guid}/channels/{channelId:guid}/note")]
    public async Task<ApiResponse<ChannelNoteDto>> SaveNote(Guid teamId, Guid channelId, ChannelNoteRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveChannelNote(teamId, channelId, request.Html ?? "", request.BaseVersion), ct));

    [HttpGet("{teamId:guid}/channels/{channelId:guid}/shares")]
    public async Task<ApiResponse<IReadOnlyList<ChannelShareDto>>> Shares(Guid teamId, Guid channelId, CancellationToken ct) =>
        ApiResponse.Ok(OrganisationApps.IsApp(User)
            ? await mediator.Send(new GetOrganisationChannelShares(teamId, channelId), ct) : await mediator.Send(new GetChannelShares(teamId, channelId), ct));

    [HttpPost("{teamId:guid}/channels/{channelId:guid}/shares/{targetTeamId:guid}")]
    public async Task<ApiResponse<IReadOnlyList<ChannelShareDto>>> Share(Guid teamId, Guid channelId, Guid targetTeamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ShareChannelWithTeam(teamId, channelId, targetTeamId), ct));

    [HttpDelete("{teamId:guid}/channels/{channelId:guid}/shares/{targetTeamId:guid}")]
    public async Task<ApiResponse<object>> Unshare(Guid teamId, Guid channelId, Guid targetTeamId, CancellationToken ct)
    {
        await mediator.Send(new UnshareChannel(teamId, channelId, targetTeamId), ct);
        return ApiResponse.Ok<object>(new { removed = true });
    }

    [HttpPost("{teamId:guid}/channels/{channelId:guid}/shares/{targetTeamId:guid}/approve")]
    public async Task<ApiResponse<IReadOnlyList<ChannelShareDto>>> ApproveShare(Guid teamId, Guid channelId, Guid targetTeamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ApproveChannelShare(teamId, channelId, targetTeamId, true), ct));

    [HttpPost("{teamId:guid}/channels/{channelId:guid}/shares/{targetTeamId:guid}/reject")]
    public async Task<ApiResponse<IReadOnlyList<ChannelShareDto>>> RejectShare(Guid teamId, Guid channelId, Guid targetTeamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ApproveChannelShare(teamId, channelId, targetTeamId, false), ct));

    [HttpGet("{teamId:guid}/channels/{channelId:guid}/share-targets")]
    public async Task<ApiResponse<IReadOnlyList<ChannelShareTargetDto>>> ShareTargets(Guid teamId, Guid channelId, [FromQuery] Guid ownerId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChannelShareTargets(teamId, channelId, ownerId), ct));

    [HttpGet("{teamId:guid}/channel-invites")]
    public async Task<ApiResponse<IReadOnlyList<ChannelInviteDto>>> ChannelInvites(Guid teamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChannelInvites(teamId), ct));

    [HttpPost("{teamId:guid}/channel-invites/{channelId:guid}/accept")]
    public async Task<ApiResponse<object>> AcceptChannelInvite(Guid teamId, Guid channelId, CancellationToken ct)
    {
        await mediator.Send(new AnswerChannelInvite(teamId, channelId, true), ct);
        return ApiResponse.Ok<object>(new { accepted = true });
    }

    [HttpPost("{teamId:guid}/channel-invites/{channelId:guid}/decline")]
    public async Task<ApiResponse<object>> DeclineChannelInvite(Guid teamId, Guid channelId, CancellationToken ct)
    {
        await mediator.Send(new AnswerChannelInvite(teamId, channelId, false), ct);
        return ApiResponse.Ok<object>(new { accepted = false });
    }

    [HttpGet("templates")]
    public async Task<ApiResponse<IReadOnlyList<TeamTemplateDto>>> Templates([FromQuery] bool all, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetTeamTemplates(all), ct));

    [HttpGet("{teamId:guid}/private-channels")]
    public async Task<ApiResponse<IReadOnlyList<PrivateChannelSummaryDto>>> PrivateChannelList(Guid teamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetPrivateChannels(teamId), ct));

    [HttpGet("{teamId:guid}/channels/{channelId:guid}/members")]
    public async Task<ApiResponse<IReadOnlyList<PrivateChannelMemberDto>>> ChannelMembers(Guid teamId, Guid channelId, CancellationToken ct) =>
        ApiResponse.Ok(OrganisationApps.IsApp(User)
            ? await mediator.Send(new GetOrganisationChannelMembers(teamId, channelId), ct) : await mediator.Send(new GetChannelMembers(teamId, channelId), ct));

    /// <summary>A person of another organisation, by e-mail address, into a shared channel (direct connect, docs/00 D92).</summary>
    [HttpPost("{teamId:guid}/channels/{channelId:guid}/external-members")]
    public async Task<ApiResponse<IReadOnlyList<PrivateChannelMemberDto>>> AddExternalChannelMember(Guid teamId, Guid channelId, ExternalMemberRequest request,
        CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AddExternalChannelMember(teamId, channelId, request.Address), ct));

    /// <summary>Shared channels of other organisations the caller is in; open one with the header <c>X-BlueChat-Host</c>.</summary>
    [HttpGet("/api/v1/external-channels")]
    public async Task<ApiResponse<IReadOnlyList<ExternalChannelDto>>> ExternalChannels(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetExternalChannels(), ct));

    /// <summary>A team of another organisation, invited through its owner's address (T-073): the owner accepts at home, a channel owner approves.</summary>
    [HttpGet("{teamId:guid}/channels/{channelId:guid}/external-shares")]
    public async Task<ApiResponse<IReadOnlyList<ExternalTeamShareDto>>> ExternalShares(Guid teamId, Guid channelId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetExternalTeamShares(teamId, channelId), ct));

    [HttpPost("{teamId:guid}/channels/{channelId:guid}/external-shares")]
    public async Task<ApiResponse<IReadOnlyList<ExternalTeamShareDto>>> InviteExternalTeam(Guid teamId, Guid channelId, ExternalMemberRequest request,
        CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new InviteExternalTeam(teamId, channelId, request.Address), ct));

    [HttpPost("{teamId:guid}/channels/{channelId:guid}/external-shares/{shareId:guid}/approve")]
    public async Task<ApiResponse<IReadOnlyList<ExternalTeamShareDto>>> ApproveExternalTeam(Guid teamId, Guid channelId, Guid shareId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ApproveExternalTeam(teamId, channelId, shareId), ct));

    [HttpDelete("{teamId:guid}/channels/{channelId:guid}/external-shares/{shareId:guid}")]
    public async Task<ApiResponse<IReadOnlyList<ExternalTeamShareDto>>> RemoveExternalTeam(Guid teamId, Guid channelId, Guid shareId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RemoveExternalTeam(teamId, channelId, shareId), ct));

    /// <summary>The invited owner, through the host (<c>X-BlueChat-Host</c>), accepts with one of the teams they own at home.</summary>
    [HttpPost("{teamId:guid}/channels/{channelId:guid}/external-shares/{shareId:guid}/accept")]
    public async Task<ApiResponse<object>> AcceptExternalTeam(Guid teamId, Guid channelId, Guid shareId, ExternalShareAcceptRequest request, CancellationToken ct)
    {
        await mediator.Send(new AnswerExternalTeamInvite(teamId, channelId, shareId, true, request.TeamId), ct);
        return ApiResponse.Ok<object>(new { accepted = true });
    }

    [HttpPost("{teamId:guid}/channels/{channelId:guid}/external-shares/{shareId:guid}/decline")]
    public async Task<ApiResponse<object>> DeclineExternalTeam(Guid teamId, Guid channelId, Guid shareId, CancellationToken ct)
    {
        await mediator.Send(new AnswerExternalTeamInvite(teamId, channelId, shareId, false, null), ct);
        return ApiResponse.Ok<object>(new { declined = true });
    }

    /// <summary>At home: invites of other organisations' shared channels waiting for the caller as a team owner.</summary>
    [HttpGet("/api/v1/external-channel-invites")]
    public async Task<ApiResponse<IReadOnlyList<ExternalTeamInviteDto>>> ExternalTeamInvites(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetExternalTeamInvites(), ct));

    [HttpPost("{teamId:guid}/channels/{channelId:guid}/members")]
    public async Task<ApiResponse<IReadOnlyList<PrivateChannelMemberDto>>> AddChannelMembers(Guid teamId, Guid channelId, AddTeamMembersRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AddChannelMembers(teamId, channelId, request.UserIds ?? []), ct));

    /// <summary>Who comes into a private or shared channel by themselves (T-1033), for its owners.</summary>
    [HttpGet("{teamId:guid}/channels/{channelId:guid}/auto-add")]
    public async Task<ApiResponse<ChannelAutoAddDto>> ChannelAutoAdd(Guid teamId, Guid channelId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChannelAutoAdd(teamId, channelId), ct));

    [HttpPut("{teamId:guid}/channels/{channelId:guid}/auto-add")]
    public async Task<ApiResponse<ChannelAutoAddDto>> SetChannelAutoAdd(Guid teamId, Guid channelId, ChannelAutoAddRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetChannelAutoAdd(teamId, channelId, request.NewMembers, request.TagIds ?? []), ct));

    [HttpPut("{teamId:guid}/channels/{channelId:guid}/members/{userId:guid}")]
    public async Task<ApiResponse<IReadOnlyList<PrivateChannelMemberDto>>> SetChannelRole(Guid teamId, Guid channelId, Guid userId, ChannelRoleRequest request,
        CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetChannelMemberRole(teamId, channelId, userId, request.Role), ct));

    [HttpDelete("{teamId:guid}/channels/{channelId:guid}/members/{userId:guid}")]
    public async Task<ApiResponse<object>> RemoveChannelMember(Guid teamId, Guid channelId, Guid userId, CancellationToken ct)
    {
        await mediator.Send(new RemoveChannelMember(teamId, channelId, userId), ct);
        return ApiResponse.Ok<object>(new { removed = true });
    }

    [HttpGet("{teamId:guid}/channels/deleted")]
    public async Task<ApiResponse<IReadOnlyList<DeletedChannelDto>>> DeletedChannels(Guid teamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetDeletedChannels(teamId), ct));

    [HttpPut("{teamId:guid}/channels/{channelId:guid}")]
    public async Task<ApiResponse<ChannelDto>> UpdateChannel(Guid teamId, Guid channelId, ChannelRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new UpdateChannel(teamId, channelId, request.Name, request.Description, request.Layout), ct));

    /// <summary>Archives or restores a channel (T-738): read only while archived.</summary>
    [HttpPut("{teamId:guid}/channels/{channelId:guid}/archived")]
    public async Task<ApiResponse<ChannelDto>> SetChannelArchived(Guid teamId, Guid channelId, ArchivedBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetChannelArchived(teamId, channelId, body.Archived), ct));

    /// <summary>Team owners recommend a standard channel to the team's members (T-740).</summary>
    [HttpPut("{teamId:guid}/channels/{channelId:guid}/recommended")]
    public async Task<ApiResponse<ChannelDto>> SetChannelRecommended(Guid teamId, Guid channelId, RecommendedBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetChannelRecommended(teamId, channelId, body.Recommended), ct));

    [HttpDelete("{teamId:guid}/channels/{channelId:guid}")]
    public async Task<ApiResponse<object>> DeleteChannel(Guid teamId, Guid channelId, CancellationToken ct)
    {
        await mediator.Send(new DeleteChannel(teamId, channelId), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }

    public sealed record TabBody(string Name, string? Url, Guid? AppId = null);

    [HttpGet("{teamId:guid}/channels/{channelId:guid}/tabs")]
    public async Task<ApiResponse<IReadOnlyList<ChannelTabDto>>> Tabs(Guid teamId, Guid channelId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChannelTabs(teamId, channelId), ct));

    [HttpPost("{teamId:guid}/channels/{channelId:guid}/tabs")]
    public async Task<ApiResponse<ChannelTabDto>> AddTab(Guid teamId, Guid channelId, TabBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AddChannelTab(teamId, channelId, body.Name ?? "", body.Url ?? "", body.AppId), ct));

    public sealed record TabNameBody(string Name);

    [HttpPut("{teamId:guid}/channels/{channelId:guid}/tabs/{tabId:guid}")]
    public async Task<ApiResponse<ChannelTabDto>> RenameTab(Guid teamId, Guid channelId, Guid tabId, TabNameBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RenameChannelTab(teamId, channelId, tabId, body.Name ?? ""), ct));

    [HttpDelete("{teamId:guid}/channels/{channelId:guid}/tabs/{tabId:guid}")]
    public async Task<ApiResponse<object>> RemoveTab(Guid teamId, Guid channelId, Guid tabId, CancellationToken ct)
    {
        await mediator.Send(new RemoveChannelTab(teamId, channelId, tabId), ct);
        return ApiResponse.Ok<object>(new { removed = true });
    }

    [HttpGet("{teamId:guid}/channels/{channelId:guid}/mentions")]
    public async Task<ApiResponse<ChannelMentionsDto>> Mentions(Guid teamId, Guid channelId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChannelMentions(teamId, channelId), ct));

    [HttpGet("{teamId:guid}/channels/{channelId:guid}/posts")]
    public async Task<ApiResponse<IReadOnlyList<ChannelPostDto>>> Posts(Guid teamId, Guid channelId, [FromQuery] DateTimeOffset? before,
        [FromQuery] Guid? beforeId = null, [FromQuery] int limit = 20, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new GetChannelPosts(teamId, channelId, before, limit, beforeId), ct));

    [HttpPost("{teamId:guid}/channels/{channelId:guid}/posts")]
    public async Task<ApiResponse<ChannelPostDto>> CreatePost(Guid teamId, Guid channelId, ChannelPostRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateChannelPost(teamId, channelId, request.ClientMessageId, request.Subject, request.Text ?? "", request.Html,
            request.AnnouncementColor, request.AttachmentIds, DlpOverrideReason: request.DlpOverrideReason, Forward: request.Forward,
            AnnouncementImageId: request.AnnouncementImageId, RepliesLimited: request.RepliesLimited,
            Importance: request.Importance), ct));

    public sealed record MeetNowBody(string? Title, bool Video);

    /// <summary>Meet now in a channel (T-146): a post announces the meeting, its thread is the meeting's chat, the room opens.</summary>
    [HttpPost("{teamId:guid}/channels/{channelId:guid}/meet-now")]
    public async Task<ApiResponse<BlueChat.Application.Features.Meetings.ChannelMeetingDto>> MeetNow(Guid teamId, Guid channelId, MeetNowBody body,
        CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Meetings.MeetInChannel(teamId, channelId, body.Title, body.Video), ct));

    /// <summary>Meet now from a post's replies (T-1030): the room opens in that post; one already on is joined.</summary>
    [HttpPost("{teamId:guid}/channels/{channelId:guid}/posts/{postId:guid}/meet-now")]
    public async Task<ApiResponse<BlueChat.Application.Features.Meetings.ChannelMeetingDto>> MeetInPost(Guid teamId, Guid channelId, Guid postId,
        CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Meetings.MeetInPost(teamId, channelId, postId, true), ct));

    /// <summary>Join a channel meeting from its post: the caller joins the post's thread, then the room (T-146).</summary>
    [HttpPost("{teamId:guid}/channels/{channelId:guid}/posts/{postId:guid}/join-meeting")]
    public async Task<ApiResponse<BlueChat.Application.Features.Meetings.ChannelMeetingDto>> JoinMeeting(Guid teamId, Guid channelId, Guid postId,
        CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Meetings.JoinChannelMeeting(teamId, channelId, postId), ct));

    [HttpGet("{teamId:guid}/channels/{channelId:guid}/posts/{postId:guid}")]
    public async Task<ApiResponse<ChannelPostDto>> Post(Guid teamId, Guid channelId, Guid postId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChannelPost(teamId, channelId, postId), ct));

    [HttpPost("{teamId:guid}/channels/{channelId:guid}/posts/{postId:guid}/replies")]
    public async Task<ApiResponse<Application.Features.Chat.MessageDto>> Reply(Guid teamId, Guid channelId, Guid postId, ChannelReplyRequest request,
        CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ReplyToChannelPost(teamId, channelId, postId, request.ClientMessageId, request.Text ?? "", request.Html, request.AttachmentIds,
            DlpOverrideReason: request.DlpOverrideReason, AlsoToChannel: request.AlsoToChannel), ct));

    /// <summary>A copy of a file I may read, ready to attach to a post here (T-338, "Attach files" from the cloud).</summary>
    [HttpPost("{teamId:guid}/channels/{channelId:guid}/files/copy")]
    public async Task<ApiResponse<Application.Features.Files.FileDto>> CopyFileToChannel(Guid teamId, Guid channelId, [FromBody] ChatsController.CopyFileBody body,
        CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new Application.Features.Files.CopyFileToChat(channelId, body.FileId ?? Guid.Empty, teamId), ct));

    /// <summary>The channel's meeting recordings I may watch, newest first (T-890).</summary>
    [HttpGet("{teamId:guid}/channels/{channelId:guid}/recordings")]
    public async Task<ApiResponse<IReadOnlyList<BlueChat.Application.Features.Calls.ChatRecordingDto>>> ChannelRecordings(Guid teamId, Guid channelId,
        CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Calls.ListChannelRecordings(teamId, channelId), ct));

    [HttpPost("{teamId:guid}/channels/{channelId:guid}/files")]
    public async Task<ApiResponse<Application.Features.Files.SharedFileDto>> AddChannelFile(Guid teamId, Guid channelId, ChannelFileRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AddChannelLibraryFile(teamId, channelId, request.FileId, request.FolderId, request.DlpOverrideReason), ct));

    /// <summary>Links shared in this channel's posts and replies (T-345).</summary>
    [HttpGet("{teamId:guid}/channels/{channelId:guid}/links")]
    public async Task<ApiResponse<IReadOnlyList<Application.Features.Files.SharedLinkDto>>> ChannelLinks(Guid teamId, Guid channelId, [FromQuery] int limit = 50,
        CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new Application.Features.Files.GetChannelLinks(teamId, channelId, limit), ct));

    [HttpGet("{teamId:guid}/channels/{channelId:guid}/files")]
    public async Task<ApiResponse<IReadOnlyList<Application.Features.Files.SharedFileDto>>> ChannelFiles(Guid teamId, Guid channelId, [FromQuery] Guid? folderId,
        CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChannelFiles(teamId, channelId, FolderId: folderId), ct));

    [HttpGet("{teamId:guid}/channels/{channelId:guid}/folders")]
    public async Task<ApiResponse<IReadOnlyList<ChannelFolderDto>>> ChannelFolders(Guid teamId, Guid channelId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChannelFolders(teamId, channelId), ct));

    [HttpPost("{teamId:guid}/channels/{channelId:guid}/folders")]
    public async Task<ApiResponse<ChannelFolderDto>> CreateChannelFolder(Guid teamId, Guid channelId, ChannelFolderRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateChannelFolder(teamId, channelId, request.Name ?? "", request.ParentId), ct));

    [HttpPut("{teamId:guid}/channels/{channelId:guid}/folders/{folderId:guid}")]
    public async Task<ApiResponse<ChannelFolderDto>> RenameChannelFolder(Guid teamId, Guid channelId, Guid folderId, ChannelFolderRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RenameChannelFolder(teamId, channelId, folderId, request.Name ?? ""), ct));

    [HttpPut("{teamId:guid}/channels/{channelId:guid}/files/{fileId:guid}/folder")]
    public async Task<ApiResponse<object>> MoveChannelFile(Guid teamId, Guid channelId, Guid fileId, ChannelFileFolderRequest request, CancellationToken ct)
    {
        await mediator.Send(new MoveChannelFile(teamId, channelId, fileId, request.FolderId), ct);
        return ApiResponse.Ok<object>(new { moved = true });
    }

    [HttpDelete("{teamId:guid}/channels/{channelId:guid}/folders/{folderId:guid}")]
    public async Task<ApiResponse<object>> DeleteChannelFolder(Guid teamId, Guid channelId, Guid folderId, CancellationToken ct)
    {
        await mediator.Send(new DeleteChannelFolder(teamId, channelId, folderId), ct);
        return ApiResponse.Ok<object>(new { removed = true });
    }

    /// <summary>One message of a post (the post or a reply); also for an organisation's application with Channel.Messages.Read.All.</summary>
    [HttpGet("{teamId:guid}/channels/{channelId:guid}/posts/{postId:guid}/messages/{messageId:guid}")]
    public async Task<ApiResponse<MessageDto>> PostMessage(Guid teamId, Guid channelId, Guid postId, Guid messageId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChannelMessage(teamId, channelId, postId, messageId, OrganisationApps.IsApp(User)), ct));

    [HttpPut("{teamId:guid}/channels/{channelId:guid}/posts/{postId:guid}/messages/{messageId:guid}")]
    public async Task<ApiResponse<Application.Features.Chat.MessageDto>> EditPostMessage(Guid teamId, Guid channelId, Guid postId, Guid messageId,
        ChannelEditRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new EditChannelMessage(teamId, channelId, postId, messageId, request.Text ?? "", request.Html, request.DlpOverrideReason,
            request.Importance), ct));

    [HttpDelete("{teamId:guid}/channels/{channelId:guid}/posts/{postId:guid}/messages/{messageId:guid}")]
    public async Task<ApiResponse<Application.Features.Chat.MessageDto>> DeletePostMessage(Guid teamId, Guid channelId, Guid postId, Guid messageId,
        CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetChannelMessageDeleted(teamId, channelId, postId, messageId, true), ct));

    [HttpPost("{teamId:guid}/channels/{channelId:guid}/posts/{postId:guid}/messages/{messageId:guid}/restore")]
    public async Task<ApiResponse<Application.Features.Chat.MessageDto>> RestorePostMessage(Guid teamId, Guid channelId, Guid postId, Guid messageId,
        CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetChannelMessageDeleted(teamId, channelId, postId, messageId, false), ct));

    /// <summary>Saves a channel message for oneself (T-027); it then shows in the Saved list.</summary>
    [HttpPut("{teamId:guid}/channels/{channelId:guid}/posts/{postId:guid}/messages/{messageId:guid}/saved")]
    public async Task<ApiResponse<object>> SavePostMessage(Guid teamId, Guid channelId, Guid postId, Guid messageId, CancellationToken ct)
    {
        await mediator.Send(new SaveChannelMessage(teamId, channelId, postId, messageId, true), ct);
        return ApiResponse.Ok<object>(new { saved = true });
    }

    [HttpDelete("{teamId:guid}/channels/{channelId:guid}/posts/{postId:guid}/messages/{messageId:guid}/saved")]
    public async Task<ApiResponse<object>> UnsavePostMessage(Guid teamId, Guid channelId, Guid postId, Guid messageId, CancellationToken ct)
    {
        await mediator.Send(new SaveChannelMessage(teamId, channelId, postId, messageId, false), ct);
        return ApiResponse.Ok<object>(new { saved = false });
    }

    [HttpPut("{teamId:guid}/channels/{channelId:guid}/posts/{postId:guid}/messages/{messageId:guid}/reactions")]
    public async Task<ApiResponse<Application.Features.Chat.MessageDto>> ReactPostMessage(Guid teamId, Guid channelId, Guid postId, Guid messageId,
        ChannelReactionRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ReactToChannelMessage(teamId, channelId, postId, messageId, request.Emoji ?? "", request.Present), ct));

    [HttpPost("{teamId:guid}/channels/{channelId:guid}/restore")]
    public async Task<ApiResponse<ChannelDto>> RestoreChannel(Guid teamId, Guid channelId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RestoreChannel(teamId, channelId), ct));
}

public sealed record CreateTeamRequest(string Name, string? Description, TeamVisibility? Visibility, string FirstChannelName, IReadOnlyList<Guid>? MemberIds,
    Guid? TemplateId = null, Guid? OwnerId = null, Guid? LabelId = null);

public sealed record UpdateTeamRequest(string Name, string? Description, TeamVisibility? Visibility = null, Guid? LabelId = null);

public sealed record TeamSettingsRequest(bool MembersCanCreateUpdateChannels, bool MembersCanDeleteRestoreChannels, bool? MembersCanCreatePrivateChannels = null,
    bool? MembersCanManageTags = null, bool? MembersCanMentionTeam = null, bool? MembersCanMentionChannel = null, bool? MembersCanManageTabs = null,
    bool? GuestsCanCreateUpdateChannels = null, bool? GuestsCanDeleteChannels = null, bool? MembersCanAddRemoveApps = null,
    bool? MembersCanEditMessages = null, bool? MembersCanDeleteMessages = null, bool? GuestsCanManageTags = null);

public sealed record TagRequest(string Name, IReadOnlyList<Guid>? UserIds, string? Description = null);

public sealed record AddTeamMembersRequest(IReadOnlyList<Guid>? UserIds, TeamMemberRole? Role);

public sealed record InviteTeamGuestRequest(string? Email, string? DisplayName);

public sealed record TeamRoleRequest(TeamMemberRole Role);

public sealed record ChannelRequest(string Name, string? Description, ChannelType? Type = null, IReadOnlyList<Guid>? MemberIds = null, ChannelLayout? Layout = null,
    Guid? OwnerId = null);

public sealed record TeamCodeRequest(string? Code);

public sealed record ChannelFileRequest(Guid FileId, Guid? FolderId = null, string? DlpOverrideReason = null);

public sealed record ChannelFolderRequest(string? Name, Guid? ParentId);

public sealed record ChannelFileFolderRequest(Guid? FolderId);

public sealed record TeamImageRequest(Guid? FileId, int? Avatar = null);

public sealed record ChannelDraftRequest(string Text, Guid? PostId = null, string? Subject = null, string? Html = null, long Revision = 0, string? Device = null,
    IReadOnlyList<Guid>? FileIds = null, string? AnnouncementColor = null, Guid? BannerFileId = null, IReadOnlyList<Guid>? AlsoIn = null,
    bool RepliesLimited = false,
    MessageImportance Importance = MessageImportance.Normal);

public sealed record ChannelNoteRequest(string? Html, int BaseVersion);

public sealed record ChannelAutoAddRequest(bool NewMembers, IReadOnlyList<Guid>? TagIds);

public sealed record ChannelRoleRequest(ChannelMemberRole Role);

public sealed record CopyTeamRequest(string Name, string? Description, TeamVisibility? Visibility, bool? CopyChannels, bool? CopySettings, bool? CopyMembers,
    Guid? LabelId = null);

public sealed record CrossPostTarget(Guid TeamId, Guid ChannelId);

public sealed record CrossPostChannelsRequest(IReadOnlyList<CrossPostTarget>? Channels);

public sealed record CrossPostRequest(Guid ClientMessageId, IReadOnlyList<CrossPostTarget>? Channels, string? Subject, string? Text, string? Html,
    bool RepliesLimited = false, MessageImportance Importance = MessageImportance.Normal, string? AnnouncementColor = null, Guid? AnnouncementImageId = null);

public sealed record ChannelModerationRequest(bool Enabled, bool EveryoneExceptGuestsCanPost, bool? MembersCanReply, IReadOnlyList<Guid>? Moderators,
    bool? BotsCanPost = null, bool? ConnectorsCanPost = null, bool? MembersCanPin = null);

public sealed record OrderRequest(IReadOnlyList<Guid>? Ids);

public sealed record ChannelPreferenceRequest(bool? Hidden, bool? Pinned, bool? NotifyNewPosts = null, bool? NotifyBanner = null, bool? IncludeThreadReplies = null,
    bool? Muted = null, bool? NotifyTagMentions = null, bool? FollowNewPosts = null);

/// <summary><c>DlpOverrideReason</c> (here and in replies and edits): why it goes out past a DLP policy that allows it (T-254).</summary>
public sealed record ChannelPostRequest(Guid ClientMessageId, string? Subject, string? Text, string? Html, string? AnnouncementColor = null,
    IReadOnlyList<Guid>? AttachmentIds = null, string? DlpOverrideReason = null, IReadOnlyList<BlueChat.Infrastructure.Chat.ForwardSource>? Forward = null,
    Guid? AnnouncementImageId = null, bool RepliesLimited = false,
    MessageImportance Importance = MessageImportance.Normal);

/// <summary><c>AlsoToChannel</c>: "Thread and channel" in a threads layout channel (T-078).</summary>
public sealed record ChannelReplyRequest(Guid ClientMessageId, string? Text, string? Html, IReadOnlyList<Guid>? AttachmentIds = null,
    string? DlpOverrideReason = null, bool AlsoToChannel = false);

public sealed record SchedulePostRequest(DateTimeOffset SendAt, string? Text, string? Html = null, Guid? PostId = null, string? Subject = null,
    string? AnnouncementColor = null, Guid? AnnouncementImageId = null, IReadOnlyList<Guid>? AttachmentIds = null, bool AlsoToChannel = false,
    bool RepliesLimited = false,
    MessageImportance Importance = MessageImportance.Normal);

public sealed record UpdateScheduledPostRequest(DateTimeOffset SendAt, string? Text, string? Html = null, string? Subject = null);

public sealed record SendScheduledPostRequest(string? DlpOverrideReason = null);

public sealed record ChannelEditRequest(string? Text, string? Html, string? DlpOverrideReason = null, MessageImportance? Importance = null);

public sealed record ChannelReactionRequest(string? Emoji, bool Present);

public sealed record ExternalMemberRequest(string Address);

public sealed record ExternalShareAcceptRequest(Guid? TeamId);
