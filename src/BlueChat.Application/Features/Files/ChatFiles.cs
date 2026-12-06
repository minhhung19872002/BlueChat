using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Files;

/// <summary>A file shared in a chat, with who sent it and when (the chat's Files tab, T-043). A file put straight into a channel's
/// Files tab (T-083) has no message: who uploaded it and when.</summary>
public sealed record SharedFileDto(Guid FileId, string Name, long Size, string ContentType, bool Inline, Guid? MessageId, long? Sequence,
    Guid SentBy, DateTimeOffset SentAt);

/// <summary>Files sent in one chat that the caller may read, newest first; <c>ImagesOnly</c> gives the Photos view.</summary>
public sealed record GetChatFiles(Guid ConversationId, bool ImagesOnly = false, long? BeforeSequence = null, int Limit = 50)
    : IRequest<IReadOnlyList<SharedFileDto>>;

public sealed class GetChatFilesValidator : AbstractValidator<GetChatFiles>
{
    public GetChatFilesValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.Limit).InclusiveBetween(1, 100);
    }
}

public sealed class GetChatFilesHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetChatFiles, IReadOnlyList<SharedFileDto>>
{
    public async Task<IReadOnlyList<SharedFileDto>> Handle(GetChatFiles request, CancellationToken ct)
    {
        var member = await db.ConversationMembers.AsNoTracking().FirstOrDefaultAsync(item => item.ConversationId == request.ConversationId
            && item.UserId == currentUser.UserId, ct) ?? throw AppException.NotFound("conversation_not_found");
        var before = request.BeforeSequence ?? long.MaxValue;
        var lastVisible = member.HistoryToSequence ?? long.MaxValue;
        return await (
            from attachment in db.Attachments
            join message in db.Messages on attachment.MessageId equals message.Id
            join file in db.Files on attachment.FileId equals file.Id
            where message.ConversationId == request.ConversationId && message.DeletedAt == null && file.Status == FileStatus.Ready
                && message.Sequence >= member.HistoryFromSequence && message.Sequence <= lastVisible && message.Sequence < before
                && (!request.ImagesOnly || (file.Inline && file.ContentType.StartsWith("image/")))
            orderby message.Sequence descending, attachment.SortOrder
            select new SharedFileDto(file.Id, file.Name, file.Size, file.ContentType, file.Inline, message.Id, message.Sequence,
                message.SenderId, message.CreatedAt))
            .Take(request.Limit).ToListAsync(ct);
    }
}
