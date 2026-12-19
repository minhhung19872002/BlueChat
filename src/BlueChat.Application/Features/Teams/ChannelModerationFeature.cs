using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>Channel moderation (T-081). Microsoft: "non-private channels are unmoderated, meaning anyone can post, react,
/// and reply to posts"; "When channel moderation is on, only moderators can start new posts", or "Everyone except guests
/// can start a new post"; moderators "Control whether team members can reply to existing channel messages"; it applies to
/// standard channels, not the General or private channels
/// (support.microsoft.com/office/change-moderator-roles-and-settings-in-a-channel-6ac54758-3440-4f6a-9bd5-cebf97cb7ea6,
/// read 2026-11-29). Team owners are always moderators. Moderators also choose "Allow or disallow bots to submit channel messages"
/// and "Allow or disallow connectors to submit channel messages" (same page, read 2026-12-12; Graph channelModerationSettings
/// allowNewMessageFromBots / allowNewMessageFromConnectors, learn.microsoft.com, updated 2025-12-03). Neither source gives a
/// default; both start allowed, as apps could post before moderation was turned on.</summary>
public sealed record ChannelModeration
{
    public bool Enabled { get; init; }

    /// <summary>With moderation on: true lets everyone except guests start posts; false only moderators.</summary>
    public bool EveryoneExceptGuestsCanPost { get; init; }

    public bool MembersCanReply { get; init; } = true;

    public IReadOnlyList<Guid> Moderators { get; init; } = [];

    /// <summary>Bots (and outgoing webhooks' answers) may post and reply while moderation is on.</summary>
    public bool BotsCanPost { get; init; } = true;

    /// <summary>Incoming webhooks (connectors) may post while moderation is on.</summary>
    public bool ConnectorsCanPost { get; init; } = true;

    /// <summary>"Allow members to pin channel messages" (T-736): with moderation on, members pin posts too.</summary>
    public bool MembersCanPin { get; init; }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static ChannelModeration Parse(string json) =>
        string.IsNullOrWhiteSpace(json) ? new ChannelModeration() : JsonSerializer.Deserialize<ChannelModeration>(json, Json) ?? new ChannelModeration();

    public string Serialize() => JsonSerializer.Serialize(this, Json);

    public bool IsModerator(TeamMemberRole role, Guid userId) => role == TeamMemberRole.Owner || Moderators.Contains(userId);

    /// <summary>Throws when the person may not start a post (<paramref name="reply"/> false) or reply (true). An app's message
    /// follows the app rule, whoever it writes as.</summary>
    public void RequireMayWrite(TeamMemberRole role, Guid userId, bool reply, ChannelWriter writer = ChannelWriter.Person)
    {
        if (!Enabled)
        {
            return;
        }

        switch (writer)
        {
            case ChannelWriter.Bot when !BotsCanPost:
                throw AppException.Forbidden("channel_bots_moderated");
            case ChannelWriter.Connector when !ConnectorsCanPost:
                throw AppException.Forbidden("channel_connectors_moderated");
            case ChannelWriter.Bot or ChannelWriter.Connector:
                return;
        }

        if (IsModerator(role, userId))
        {
            return;
        }

        var allowed = reply ? MembersCanReply : EveryoneExceptGuestsCanPost && role != TeamMemberRole.Guest;
        if (!allowed)
        {
            throw AppException.Forbidden(reply ? "channel_replies_moderated" : "channel_posts_moderated");
        }
    }
}

/// <summary>Who writes a channel message: a person, a bot (its message marked by app), or an incoming webhook (named, not by app).</summary>
public enum ChannelWriter
{
    Person,
    Bot,
    Connector,
}

public static class ChannelWriters
{
    public static ChannelWriter Of(bool byApp, string? via) => byApp ? ChannelWriter.Bot : via is not null ? ChannelWriter.Connector : ChannelWriter.Person;
}

public sealed record ChannelModerationDto(bool Enabled, bool EveryoneExceptGuestsCanPost, bool MembersCanReply, IReadOnlyList<Guid> Moderators, bool YouModerate,
    bool BotsCanPost = true, bool ConnectorsCanPost = true, bool MembersCanPin = false);

public sealed record GetChannelModeration(Guid TeamId, Guid ChannelId) : IRequest<ChannelModerationDto>;

/// <summary>Team owners turn moderation on or off and choose the rules and moderators (team members).</summary>
public sealed record SetChannelModeration(Guid TeamId, Guid ChannelId, bool Enabled, bool EveryoneExceptGuestsCanPost, bool MembersCanReply,
    IReadOnlyList<Guid> Moderators, bool? BotsCanPost = null, bool? ConnectorsCanPost = null, bool? MembersCanPin = null) : IRequest<ChannelModerationDto>;

public sealed class GetChannelModerationValidator : AbstractValidator<GetChannelModeration>
{
    public GetChannelModerationValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
    }
}

public sealed class SetChannelModerationValidator : AbstractValidator<SetChannelModeration>
{
    public SetChannelModerationValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
        TeamValidation.UserIds(this, request => request.Moderators, required: false);
    }
}

public sealed class GetChannelModerationHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess posts)
    : IRequestHandler<GetChannelModeration, ChannelModerationDto>
{
    public async Task<ChannelModerationDto> Handle(GetChannelModeration request, CancellationToken ct)
    {
        var (_, channel) = await posts.RequireChannelAsync(request.TeamId, request.ChannelId, write: false, ct);
        var role = await posts.RoleInTeamAsync(request.TeamId, ct);
        var moderation = ChannelModeration.Parse((await db.Channels.AsNoTracking().SingleAsync(item => item.Id == channel.Id, ct)).Moderation);
        return new ChannelModerationDto(moderation.Enabled, moderation.EveryoneExceptGuestsCanPost, moderation.MembersCanReply, moderation.Moderators,
            moderation.IsModerator(role, currentUser.UserId), moderation.BotsCanPost, moderation.ConnectorsCanPost, moderation.MembersCanPin);
    }
}

public sealed class SetChannelModerationHandler(BlueChatDbContext db, TeamAccess teams) : IRequestHandler<SetChannelModeration, ChannelModerationDto>
{
    public async Task<ChannelModerationDto> Handle(SetChannelModeration request, CancellationToken ct)
    {
        var (team, _) = await teams.RequireOwnerAsync(request.TeamId, ct);
        TeamAccess.RequireActive(team);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await teams.LockAsync(team.Id, ct);
        var channel = await db.Channels.FirstOrDefaultAsync(item => item.Id == request.ChannelId && item.TeamId == team.Id, ct)
            ?? throw AppException.NotFound("channel_not_found");
        if (channel.IsGeneral || channel.Type != ChannelType.Standard)
        {
            throw AppException.BadRequest("channel_moderation_unavailable");
        }

        var moderators = request.Moderators.Distinct().ToList();
        if (moderators.Count > 0 && await db.TeamMembers.CountAsync(member => member.TeamId == team.Id && moderators.Contains(member.UserId), ct) != moderators.Count)
        {
            throw AppException.BadRequest("channel_members_not_in_team");
        }

        var before = ChannelModeration.Parse(channel.Moderation);
        var moderation = new ChannelModeration
        {
            Enabled = request.Enabled, EveryoneExceptGuestsCanPost = request.EveryoneExceptGuestsCanPost, MembersCanReply = request.MembersCanReply, Moderators = moderators,
            BotsCanPost = request.BotsCanPost ?? before.BotsCanPost, ConnectorsCanPost = request.ConnectorsCanPost ?? before.ConnectorsCanPost,
            MembersCanPin = request.MembersCanPin ?? before.MembersCanPin,
        };
        channel.Moderation = moderation.Serialize();
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await teams.PublishAsync(team.Id, null, ct);
        return new ChannelModerationDto(moderation.Enabled, moderation.EveryoneExceptGuestsCanPost, moderation.MembersCanReply, moderation.Moderators,
            YouModerate: true, moderation.BotsCanPost, moderation.ConnectorsCanPost, moderation.MembersCanPin);
    }
}
