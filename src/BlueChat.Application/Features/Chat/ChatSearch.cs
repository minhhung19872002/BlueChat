using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>Find messages in one chat (T-044), newest first, ignoring case and accents ("dang" finds "Đặng"). The text
/// and the names of attached files are searched. <paramref name="HasAttachment"/> keeps only messages with files, and
/// then the query may be empty (list every message with files). Only what the caller may read is searched; deleted
/// messages and system notices are not.</summary>
public sealed record SearchMessages(Guid ConversationId, string Query, int Limit = 20, bool HasAttachment = false)
    : IRequest<IReadOnlyList<MessageDto>>;

public sealed class SearchMessagesValidator : AbstractValidator<SearchMessages>
{
    public SearchMessagesValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        // NUL cannot be sent to PostgreSQL as text; such a query is refused rather than failing on the server.
        RuleFor(request => request.Query).NotNull().Must((request, query) => IsValid(query, request.HasAttachment))
            .WithErrorCode("search_invalid");
        RuleFor(request => request.Limit).InclusiveBetween(1, 50);
    }

    private static bool IsValid(string? query, bool hasAttachment)
    {
        if (query is null || query.Contains('\0')) return false;
        var length = query.Trim().Length;
        return length <= 200 && (length >= 2 || (length == 0 && hasAttachment));
    }
}

public sealed class SearchMessagesHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<SearchMessages, IReadOnlyList<MessageDto>>
{
    public async Task<IReadOnlyList<MessageDto>> Handle(SearchMessages request, CancellationToken ct)
    {
        var member = await MessageAccess.RequireReaderAsync(db, currentUser, request.ConversationId, ct);
        var query = request.Query.Trim();
        var messages = db.Messages.AsNoTracking().Where(message => message.ConversationId == request.ConversationId
            && message.DeletedAt == null && message.Kind == MessageKind.Text
            && message.Sequence >= member.HistoryFromSequence
            && (member.HistoryToSequence == null || message.Sequence <= member.HistoryToSequence));
        var attachments = db.Attachments.Where(attachment => attachment.ConversationId == request.ConversationId);
        if (request.HasAttachment)
        {
            messages = messages.Where(message => attachments.Any(attachment => attachment.MessageId == message.Id));
        }

        if (query.Length > 0)
        {
            var pattern = LikePattern.Contains(query);
            var namedFiles = attachments.Join(db.Files, attachment => attachment.FileId, file => file.Id, (attachment, file) => new { attachment.MessageId, file.Name })
                .Where(named => EF.Functions.Like(BlueChatDbContext.Fold(named.Name), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter))
                .Select(named => named.MessageId);
            messages = messages.Where(message => EF.Functions.Like(BlueChatDbContext.Fold(message.BodyText), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter)
                || namedFiles.Contains(message.Id));
        }

        var rows = await messages.OrderByDescending(message => message.Sequence).Take(request.Limit).ToListAsync(ct);
        return (await MessageViews.LoadAsync(db, rows, ct, MessageAccess.Window(member))).Select(SendMessageHandler.ToDto).ToList();
    }
}
