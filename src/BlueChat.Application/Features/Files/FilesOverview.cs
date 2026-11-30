using BlueChat.Application.Features.Search;
using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Files;

/// <summary>The Files screen (spec 8.7, T-123): "tệp gần đây, tệp tôi đã chia sẻ, tệp trong các nhóm".</summary>
public enum FilesView
{
    Recent,
    SharedByMe,
    InTeams,
}

public sealed record GetFilesOverview(FilesView View, int Limit = 100) : IRequest<IReadOnlyList<FileHitDto>>;

public sealed class GetFilesOverviewValidator : AbstractValidator<GetFilesOverview>
{
    public GetFilesOverviewValidator()
    {
        RuleFor(request => request.View).IsInEnum();
        RuleFor(request => request.Limit).InclusiveBetween(1, 200);
    }
}

/// <summary>Files of messages the caller may read (the search's reading rule), newest first: all of them, the caller's own,
/// or those of channels.</summary>
public sealed class GetFilesOverviewHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetFilesOverview, IReadOnlyList<FileHitDto>>
{
    public async Task<IReadOnlyList<FileHitDto>> Handle(GetFilesOverview request, CancellationToken ct)
    {
        var messages = MessageReading.Readable(db, currentUser.UserId);
        var rows = from attachment in db.Attachments.AsNoTracking()
                   join file in db.Files.AsNoTracking() on attachment.FileId equals file.Id
                   join message in messages on attachment.MessageId equals message.Id
                   join conversation in db.Conversations.AsNoTracking() on message.ConversationId equals conversation.Id
                   where file.Status == FileStatus.Ready
                   select new { file, message, conversation };
        rows = request.View switch
        {
            FilesView.SharedByMe => rows.Where(row => row.message.SenderId == currentUser.UserId),
            FilesView.InTeams => rows.Where(row => row.conversation.ChannelId != null),
            _ => rows,
        };
        var list = await rows.OrderByDescending(row => row.message.CreatedAt).ThenBy(row => row.file.Id).Take(request.Limit)
            .Select(row => new
            {
                row.file.Id, row.file.Name, row.file.Size, MessageId = row.message.Id, row.message.ConversationId, row.message.Sequence,
                row.conversation.TeamId, row.conversation.ChannelId, row.message.CreatedAt, row.conversation.Title,
                Team = db.Teams.Where(team => team.Id == row.conversation.TeamId).Select(team => team.Name).FirstOrDefault(),
                Channel = db.Channels.Where(channel => channel.Id == row.conversation.ChannelId).Select(channel => channel.Name).FirstOrDefault(),
            }).ToListAsync(ct);
        return list.Select(row => new FileHitDto(row.Id, row.Name, row.Size, row.MessageId, row.ConversationId, row.Sequence, row.TeamId, row.ChannelId,
            row.CreatedAt, row.ChannelId is not null ? $"{row.Team} · {row.Channel}" : row.Title)).ToList();
    }
}
