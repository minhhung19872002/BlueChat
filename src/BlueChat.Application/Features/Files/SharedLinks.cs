using System.Net;
using System.Text.RegularExpressions;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Files;

/// <summary>
/// A web link someone shared in a chat or channel, with the message it came from (T-345). Microsoft Support "What's new in Microsoft
/// Teams", January 2026 (read 2026-12-13): the channel's Files tab became "Shared", listing the files and links shared there.
/// </summary>
public sealed record SharedLinkDto(string Url, Guid MessageId, long Sequence, Guid ConversationId, Guid SentBy, DateTimeOffset SentAt);

/// <summary>Links shared in one chat that the caller may read, newest first, each address once.</summary>
public sealed record GetChatLinks(Guid ConversationId, int Limit = 50) : IRequest<IReadOnlyList<SharedLinkDto>>;

/// <summary>Links shared in a channel's posts and replies, newest first, each address once.</summary>
public sealed record GetChannelLinks(Guid TeamId, Guid ChannelId, int Limit = 50) : IRequest<IReadOnlyList<SharedLinkDto>>;

public sealed class GetChatLinksValidator : AbstractValidator<GetChatLinks>
{
    public GetChatLinksValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.Limit).InclusiveBetween(1, 100);
    }
}

public sealed class GetChannelLinksValidator : AbstractValidator<GetChannelLinks>
{
    public GetChannelLinksValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
        RuleFor(request => request.Limit).InclusiveBetween(1, 100);
    }
}

public static partial class SharedLinks
{
    /// <summary>How many recent messages with a link are read to fill one list.</summary>
    public const int MessagesScanned = 500;

    [GeneratedRegex("href=\"(https?://[^\"]{1,2048})\"", RegexOptions.IgnoreCase)]
    private static partial Regex Href();

    [GeneratedRegex(@"https?://[^\s<>""']{1,2048}", RegexOptions.IgnoreCase)]
    private static partial Regex Bare();

    /// <summary>The http(s) addresses of one message: its links, then addresses typed as text; each once, in order.</summary>
    public static IEnumerable<string> Of(string html, string text)
    {
        var found = Href().Matches(html).Select(match => WebUtility.HtmlDecode(match.Groups[1].Value))
            .Concat(Bare().Matches(text).Select(match => match.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')')));
        return found.Where(url => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https").Distinct();
    }

    public static IReadOnlyList<SharedLinkDto> Collect(IEnumerable<(Guid Id, long Sequence, Guid ConversationId, Guid SenderId, DateTimeOffset CreatedAt, string Html, string Text)> messages,
        int limit)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var links = new List<SharedLinkDto>();
        foreach (var message in messages)
        {
            foreach (var url in Of(message.Html, message.Text))
            {
                if (seen.Add(url))
                {
                    links.Add(new SharedLinkDto(url, message.Id, message.Sequence, message.ConversationId, message.SenderId, message.CreatedAt));
                    if (links.Count == limit)
                    {
                        return links;
                    }
                }
            }
        }

        return links;
    }
}

public sealed class GetChatLinksHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetChatLinks, IReadOnlyList<SharedLinkDto>>
{
    public async Task<IReadOnlyList<SharedLinkDto>> Handle(GetChatLinks request, CancellationToken ct)
    {
        var member = await db.ConversationMembers.AsNoTracking().FirstOrDefaultAsync(item => item.ConversationId == request.ConversationId
            && item.UserId == currentUser.UserId, ct) ?? throw AppException.NotFound("conversation_not_found");
        var lastVisible = member.HistoryToSequence ?? long.MaxValue;
        var rows = await db.Messages.AsNoTracking()
            .Where(message => message.ConversationId == request.ConversationId && message.DeletedAt == null && message.Kind == MessageKind.Text
                && message.Sequence >= member.HistoryFromSequence && message.Sequence <= lastVisible
                && (message.BodyText.Contains("http://") || message.BodyText.Contains("https://") || message.BodyHtml.Contains("href=\"http")))
            .OrderByDescending(message => message.Sequence).Take(SharedLinks.MessagesScanned)
            .Select(message => new { message.Id, message.Sequence, message.ConversationId, message.SenderId, message.CreatedAt, message.BodyHtml, message.BodyText })
            .ToListAsync(ct);
        return SharedLinks.Collect(rows.Select(row => (row.Id, row.Sequence, row.ConversationId, row.SenderId, row.CreatedAt, row.BodyHtml, row.BodyText)), request.Limit);
    }
}

public sealed class GetChannelLinksHandler(BlueChatDbContext db, ChannelPostAccess access) : IRequestHandler<GetChannelLinks, IReadOnlyList<SharedLinkDto>>
{
    public async Task<IReadOnlyList<SharedLinkDto>> Handle(GetChannelLinks request, CancellationToken ct)
    {
        await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: false, ct);
        var rows = await (
            from message in db.Messages.AsNoTracking()
            join conversation in db.Conversations on message.ConversationId equals conversation.Id
            where conversation.ChannelId == request.ChannelId && conversation.Type == ConversationType.ChannelThread
                && message.DeletedAt == null && message.Kind == MessageKind.Text
                && (message.BodyText.Contains("http://") || message.BodyText.Contains("https://") || message.BodyHtml.Contains("href=\"http"))
            orderby message.CreatedAt descending
            select new { message.Id, message.Sequence, message.ConversationId, message.SenderId, message.CreatedAt, message.BodyHtml, message.BodyText })
            .Take(SharedLinks.MessagesScanned).ToListAsync(ct);
        return SharedLinks.Collect(rows.Select(row => (row.Id, row.Sequence, row.ConversationId, row.SenderId, row.CreatedAt, row.BodyHtml, row.BodyText)), request.Limit);
    }
}
