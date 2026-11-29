using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>Find messages in one chat (T-044), newest first, ignoring case and accents ("dang" finds "Đặng"). Only what
/// the caller may read is searched; deleted messages and system notices are not.</summary>
public sealed record SearchMessages(Guid ConversationId, string Query, int Limit = 20) : IRequest<IReadOnlyList<MessageDto>>;

public sealed class SearchMessagesValidator : AbstractValidator<SearchMessages>
{
    public SearchMessagesValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.Query).NotNull().Must(query => query.Trim().Length is >= 2 and <= 200).WithErrorCode("search_invalid");
        RuleFor(request => request.Limit).InclusiveBetween(1, 50);
    }
}

public sealed class SearchMessagesHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<SearchMessages, IReadOnlyList<MessageDto>>
{
    public async Task<IReadOnlyList<MessageDto>> Handle(SearchMessages request, CancellationToken ct)
    {
        var member = await MessageAccess.RequireReaderAsync(db, currentUser, request.ConversationId, ct);
        var pattern = "%" + Escape(request.Query.Trim()) + "%";
        var rows = await db.Messages.AsNoTracking().Where(message => message.ConversationId == request.ConversationId
                && message.DeletedAt == null && message.Kind == MessageKind.Text
                && message.Sequence >= member.HistoryFromSequence
                && (member.HistoryToSequence == null || message.Sequence <= member.HistoryToSequence)
                && EF.Functions.Like(BlueChatDbContext.Fold(message.BodyText), BlueChatDbContext.Fold(pattern), "\\"))
            .OrderByDescending(message => message.Sequence).Take(request.Limit).ToListAsync(ct);
        return (await MessageViews.LoadAsync(db, rows, ct)).Select(SendMessageHandler.ToDto).ToList();
    }

    /// <summary>The query is literal text: LIKE wildcards in it match themselves.</summary>
    private static string Escape(string query) =>
        query.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
}
