using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>Find messages in one chat (T-044), newest first, ignoring case and accents ("dang" finds "Đặng"). The text
/// (also of forwarded copies, cards and poll answers, BUG-302) and the names of attached files are searched. <paramref name="HasAttachment"/> keeps only messages with files, and
/// then the query may be empty (list every message with files). Only what the caller may read is searched; deleted
/// messages and system notices are not. T-312 (Microsoft Support "What's new in Microsoft Teams", June 2026, read 2026-12-13: search in
/// chats "with filters for file type, sender and date"): <paramref name="SenderId"/>, a day range (<paramref name="From"/> inclusive,
/// <paramref name="To"/> exclusive) and <paramref name="FileType"/> (a message with such a file); any filter lets the query be empty.</summary>
public sealed record SearchMessages(Guid ConversationId, string Query, int Limit = 20, bool HasAttachment = false, Guid? SenderId = null,
    DateTimeOffset? From = null, DateTimeOffset? To = null, string? FileType = null)
    : IRequest<IReadOnlyList<MessageDto>>;

/// <summary>The kinds of file a chat search can keep (T-312), by the detected content type or, for office files, the name's extension.</summary>
public static class SearchFileTypes
{
    /// <summary>Documents: .doc(x), .odt, .rtf, .txt, .md; spreadsheets: .xls(x), .ods, .csv; presentations: .ppt(x), .odp.</summary>
    public static readonly IReadOnlyList<string> All = ["image", "video", "audio", "pdf", "document", "spreadsheet", "presentation"];

    /// <summary>The ids of the messages among <paramref name="attachments"/> that carry a file of this kind (one of <see cref="All"/>).</summary>
    public static IQueryable<Guid> MessagesWith(IQueryable<MessageAttachment> attachments, BlueChatDbContext db, string type)
    {
        var files = attachments.Join(db.Files, attachment => attachment.FileId, file => file.Id, (attachment, file) => new { attachment.MessageId, file.Name, file.ContentType });
        files = type switch
        {
            "image" => files.Where(file => file.ContentType.StartsWith("image/")),
            "video" => files.Where(file => file.ContentType.StartsWith("video/")),
            "audio" => files.Where(file => file.ContentType.StartsWith("audio/")),
            "pdf" => files.Where(file => file.ContentType == "application/pdf" || file.Name.ToLower().EndsWith(".pdf")),
            "document" => files.Where(file => file.Name.ToLower().EndsWith(".doc") || file.Name.ToLower().EndsWith(".docx") || file.Name.ToLower().EndsWith(".odt") || file.Name.ToLower().EndsWith(".rtf") || file.Name.ToLower().EndsWith(".txt") || file.Name.ToLower().EndsWith(".md")),
            "spreadsheet" => files.Where(file => file.Name.ToLower().EndsWith(".xls") || file.Name.ToLower().EndsWith(".xlsx") || file.Name.ToLower().EndsWith(".ods") || file.Name.ToLower().EndsWith(".csv")),
            _ => files.Where(file => file.Name.ToLower().EndsWith(".ppt") || file.Name.ToLower().EndsWith(".pptx") || file.Name.ToLower().EndsWith(".odp")),
        };
        return files.Select(file => file.MessageId);
    }
}

public sealed class SearchMessagesValidator : AbstractValidator<SearchMessages>
{
    public SearchMessagesValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        // NUL cannot be sent to PostgreSQL as text; such a query is refused rather than failing on the server.
        RuleFor(request => request.Query).NotNull().Must((request, query) => IsValid(query, Filtered(request)))
            .WithErrorCode("search_invalid");
        RuleFor(request => request.FileType).Must(type => type is null || SearchFileTypes.All.Contains(type)).WithErrorCode("search_invalid");
        RuleFor(request => request).Must(request => request.From is null || request.To is null || request.From < request.To)
            .WithErrorCode("search_invalid");
        RuleFor(request => request.Limit).InclusiveBetween(1, 50);
    }

    private static bool Filtered(SearchMessages request) =>
        request.HasAttachment || request.SenderId is not null || request.From is not null || request.To is not null || request.FileType is not null;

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

        if (request.SenderId is { } sender)
        {
            messages = messages.Where(message => message.SenderId == sender);
        }

        if (request.From is { } from)
        {
            var since = from.ToUniversalTime();
            messages = messages.Where(message => message.CreatedAt >= since);
        }

        if (request.To is { } to)
        {
            var until = to.ToUniversalTime();
            messages = messages.Where(message => message.CreatedAt < until);
        }

        if (request.FileType is { } type)
        {
            var withType = SearchFileTypes.MessagesWith(attachments, db, type);
            messages = messages.Where(message => withType.Contains(message.Id));
        }

        if (query.Length > 0)
        {
            var pattern = LikePattern.Contains(query);
            var namedFiles = attachments.Join(db.Files, attachment => attachment.FileId, file => file.Id, (attachment, file) => new { attachment.MessageId, file.Name })
                .Where(named => EF.Functions.Like(BlueChatDbContext.Fold(named.Name), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter))
                .Select(named => named.MessageId);
            var carrying = Search.CarriedContent.InCopiesAndCards(db, query).Where(message => message.ConversationId == request.ConversationId).Select(message => message.Id);
            var polls = Search.CarriedContent.Polls(db, query).Where(poll => poll.ConversationId == request.ConversationId).Select(poll => poll.MessageId);
            messages = messages.Where(message => EF.Functions.Like(BlueChatDbContext.Fold(message.BodyText), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter)
                || namedFiles.Contains(message.Id) || carrying.Contains(message.Id) || polls.Contains(message.Id));
        }

        var rows = await messages.OrderByDescending(message => message.Sequence).Take(request.Limit).ToListAsync(ct);
        return (await MessageViews.LoadAsync(db, rows, ct, MessageAccess.Window(member))).Select(SendMessageHandler.ToDto).ToList();
    }
}
