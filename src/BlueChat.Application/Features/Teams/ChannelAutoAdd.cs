using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>Who comes into a private or shared channel by themselves (T-1033): new members of the team, people given one of the tags.</summary>
public sealed record ChannelAutoAddDto(bool NewMembers, IReadOnlyList<Guid> TagIds);

public sealed record GetChannelAutoAdd(Guid TeamId, Guid ChannelId) : IRequest<ChannelAutoAddDto>;

/// <summary>Channel owners only. People who have a newly chosen tag now come in at once.</summary>
public sealed record SetChannelAutoAdd(Guid TeamId, Guid ChannelId, bool NewMembers, IReadOnlyList<Guid> TagIds) : IRequest<ChannelAutoAddDto>;

public sealed class GetChannelAutoAddValidator : AbstractValidator<GetChannelAutoAdd>
{
    public GetChannelAutoAddValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
    }
}

public sealed class SetChannelAutoAddValidator : AbstractValidator<SetChannelAutoAdd>
{
    public SetChannelAutoAddValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
        RuleFor(request => request.TagIds).NotNull().Must(ids => ids is null || (ids.Count <= TeamTags.MaxTags && ids.Distinct().Count() == ids.Count));
    }
}

public sealed class GetChannelAutoAddHandler(BlueChatDbContext db, PrivateChannelAccess access) : IRequestHandler<GetChannelAutoAdd, ChannelAutoAddDto>
{
    public async Task<ChannelAutoAddDto> Handle(GetChannelAutoAdd request, CancellationToken ct)
    {
        var (_, channel, _) = await access.RequireAsync(request.TeamId, request.ChannelId, owner: true, ct);
        // A tag deleted since is not there any more.
        var tags = await db.TeamTags.Where(tag => tag.TeamId == channel.TeamId && channel.AutoAddTags.Contains(tag.Id)).Select(tag => tag.Id).ToListAsync(ct);
        return new ChannelAutoAddDto(channel.AutoAddNewMembers, tags);
    }
}

public sealed class SetChannelAutoAddHandler(BlueChatDbContext db, PrivateChannelAccess access, TeamAccess teams)
    : IRequestHandler<SetChannelAutoAdd, ChannelAutoAddDto>
{
    public async Task<ChannelAutoAddDto> Handle(SetChannelAutoAdd request, CancellationToken ct)
    {
        var (team, found, _) = await access.RequireAsync(request.TeamId, request.ChannelId, owner: true, ct);
        TeamAccess.RequireActive(team);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Tags and the team's people stand still meanwhile: nobody given a tag now is missed.
        await teams.LockAsync(team.Id, ct);
        if (await db.TeamTags.CountAsync(tag => tag.TeamId == team.Id && request.TagIds.Contains(tag.Id), ct) != request.TagIds.Count)
        {
            throw AppException.NotFound("tag_not_found");
        }

        var channel = await db.Channels.FirstAsync(item => item.Id == found.Id, ct);
        var added = request.TagIds.Where(id => !channel.AutoAddTags.Contains(id)).ToList();
        channel.AutoAddNewMembers = request.NewMembers;
        channel.AutoAddTags = [.. request.TagIds];
        if (added.Count > 0)
        {
            var people = await (from item in db.TeamTagMembers
                                join member in db.TeamMembers on new { item.TeamId, item.UserId } equals new { member.TeamId, member.UserId }
                                where added.Contains(item.TagId)
                                select item.UserId).Distinct().ToListAsync(ct);
            await ChannelAutoMembers.PutInAsync(db, channel.Id, team.Id, people, ct);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await teams.PublishAsync(team.Id, null, ct);
        return new ChannelAutoAddDto(channel.AutoAddNewMembers, request.TagIds);
    }
}
