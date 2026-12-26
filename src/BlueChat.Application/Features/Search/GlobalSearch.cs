using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Search;

/// <summary>What to look for (spec 8.6). <c>All</c> returns a few of each kind for the suggestions while typing.</summary>
public enum SearchScope
{
    All,
    Messages,
    People,
    Teams,
    Files,
}

/// <summary>One search across BlueChat (spec 8.6, docs/00 D29): messages, people, teams and channels, files, with filters.
/// Words match without accents or case, in any language BlueChat speaks. Only what the caller may read is returned, and
/// that is decided inside the query. <c>TeamId</c> (and <c>ChannelId</c>) keep messages and files to one team (channel);
/// <c>Cursor</c> is the <c>Next</c> of the page before, for messages or files alone (T-110, T-111). <c>FileType</c> keeps messages with a
/// file of that kind (<see cref="BlueChat.Application.Features.Chat.SearchFileTypes"/>; T-364). <c>Subject</c> keeps channel posts whose subject has
/// those words, <c>ChatId</c> one group chat (T-709; Microsoft Support "Search for messages and more in Microsoft Teams", read 2026-12-15:
/// "Subject: …", "In: Channel or group chat name").</summary>
public sealed record GlobalSearch(string Query, SearchScope Scope = SearchScope.All, Guid? From = null, DateTimeOffset? After = null,
    DateTimeOffset? Before = null, bool HasFile = false, bool MentionsMe = false, int Limit = 20, Guid? TeamId = null, Guid? ChannelId = null,
    string? Cursor = null, string? FileType = null, string? Subject = null, Guid? ChatId = null, bool HideApps = false) : IRequest<SearchResultsDto>;

/// <summary>A message hit: a chat (<c>ConversationId</c>, <c>Sequence</c>) or a channel post (<c>TeamId</c>, <c>ChannelId</c>,
/// <c>PostId</c>), to open in context.</summary>
public sealed record MessageHitDto(Guid MessageId, Guid ConversationId, long Sequence, Guid? TeamId, Guid? ChannelId, Guid? PostId,
    Guid SenderId, string? SenderName, string Text, DateTimeOffset SentAt, string? Place);

public sealed record PersonHitDto(Guid UserId, string DisplayName, string? Email);

public sealed record ChannelHitDto(Guid TeamId, string TeamName, Guid? ChannelId, string? ChannelName);

public sealed record FileHitDto(Guid FileId, string Name, long Size, Guid MessageId, Guid ConversationId, long Sequence, Guid? TeamId, Guid? ChannelId,
    DateTimeOffset SentAt, string? Place, string? ContentType = null, bool Inline = false, Guid? SenderId = null, string? SenderName = null,
    bool Favorite = false);

/// <summary><c>Next</c>: there may be more messages or files (the scope asked for); pass it back as <c>cursor</c>.</summary>
public sealed record SearchResultsDto(IReadOnlyList<MessageHitDto> Messages, IReadOnlyList<PersonHitDto> People, IReadOnlyList<ChannelHitDto> Teams,
    IReadOnlyList<FileHitDto> Files, string? Next = null);

/// <summary>Where a page of messages or files ended: newest first by sending time, then message id, then file id (unique).</summary>
public sealed record SearchCursor(DateTimeOffset At, Guid MessageId, Guid FileId)
{
    public override string ToString() => $"{At.UtcTicks}_{MessageId:N}_{FileId:N}";

    public static SearchCursor? Parse(string? text)
    {
        var parts = text?.Split('_');
        return parts is [var ticks, var message, var file] && long.TryParse(ticks, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var t)
            && t >= DateTimeOffset.MinValue.UtcTicks && t <= DateTimeOffset.MaxValue.UtcTicks
            && Guid.TryParseExact(message, "N", out var m) && Guid.TryParseExact(file, "N", out var f)
            ? new SearchCursor(new DateTimeOffset(t, TimeSpan.Zero), m, f)
            : null;
    }
}

public sealed class GlobalSearchValidator : AbstractValidator<GlobalSearch>
{
    public GlobalSearchValidator()
    {
        RuleFor(request => request.Query).NotNull().Must((request, query) =>
        {
            var length = query.Trim().Length;
            // A filter alone may search with no words (all files, all mentions of me…).
            return length <= 200 && (length >= 2 || (length == 0 && (request.HasFile || request.MentionsMe || request.From is not null || request.After is not null
                || request.FileType is not null || !string.IsNullOrWhiteSpace(request.Subject) || request.ChatId is not null
                || request.TeamId is not null)));
        }).WithErrorCode("search_query_invalid");
        RuleFor(request => request.Scope).IsInEnum();
        RuleFor(request => request.Subject).MaximumLength(200);
        // One place at a time: a team (or channel) or a chat.
        RuleFor(request => request.ChatId).Null().When(request => request.TeamId is not null).WithErrorCode("search_query_invalid");
        RuleFor(request => request.Limit).InclusiveBetween(1, 50);
        RuleFor(request => request).Must(request => request.After is null || request.Before is null || request.After < request.Before)
            .WithErrorCode("search_query_invalid");
        // A channel belongs to its team; a page goes on one list only.
        RuleFor(request => request.TeamId).NotNull().When(request => request.ChannelId is not null).WithErrorCode("search_query_invalid");
        RuleFor(request => request.FileType).Must(type => type is null || BlueChat.Application.Features.Chat.SearchFileTypes.All.Contains(type))
            .WithErrorCode("search_query_invalid");
        RuleFor(request => request.Cursor).Must(cursor => SearchCursor.Parse(cursor) is not null)
            .When(request => request.Cursor is not null).WithErrorCode("search_cursor_invalid");
        RuleFor(request => request.Scope).Must(scope => scope is SearchScope.Messages or SearchScope.Files)
            .When(request => request.Cursor is not null).WithErrorCode("search_cursor_invalid");
    }
}

public sealed class GlobalSearchHandler(BlueChatDbContext db, ICurrentUser currentUser, BlueChat.Infrastructure.Compliance.InformationBarriers barriers)
    : IRequestHandler<GlobalSearch, SearchResultsDto>
{
    /// <summary>In "all", each kind gives this many: suggestions, not the full list.</summary>
    public const int SuggestionCount = 5;

    public async Task<SearchResultsDto> Handle(GlobalSearch request, CancellationToken ct)
    {
        var query = request.Query.Trim();
        var pattern = LikePattern.Contains(query);
        var take = request.Scope == SearchScope.All ? SuggestionCount : request.Limit;
        bool Wants(SearchScope scope) => request.Scope == SearchScope.All || request.Scope == scope;

        var messages = Wants(SearchScope.Messages) ? await MessagesAsync(request, query, pattern, take, ct) : [];
        var files = Wants(SearchScope.Files) ? await FilesAsync(request, query, pattern, take, ct) : [];
        // A full page of the one list asked for: there may be more after its last hit.
        var next = request.Scope switch
        {
            SearchScope.Messages when messages.Count == take => new SearchCursor(messages[^1].SentAt, messages[^1].MessageId, Guid.Empty).ToString(),
            SearchScope.Files when files.Count == take => new SearchCursor(files[^1].SentAt, files[^1].MessageId, files[^1].FileId).ToString(),
            _ => null,
        };
        var inPlace = request.TeamId is not null || request.ChatId is not null || !string.IsNullOrWhiteSpace(request.Subject);
        var hidden = (await barriers.BlockedForAsync(currentUser.UserId, ct)).ToList(); // information barriers (T-253)
        var people = Wants(SearchScope.People) && query.Length > 0 && !request.HasFile && !request.MentionsMe && !inPlace
            ? await db.Users.AsNoTracking().Where(user => user.Status == UserStatus.Active && !hidden.Contains(user.Id)
                    && (EF.Functions.Like(BlueChatDbContext.Fold(user.DisplayName), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter)
                        || (user.Email != null && EF.Functions.Like(BlueChatDbContext.Fold(user.Email), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter))))
                .OrderBy(user => user.DisplayName).ThenBy(user => user.Id).Take(take)
                .Select(user => new PersonHitDto(user.Id, user.DisplayName, user.Email)).ToListAsync(ct)
            : [];
        var teams = Wants(SearchScope.Teams) && query.Length > 0 && !request.HasFile && !request.MentionsMe && !inPlace
            ? await TeamsAsync(pattern, take, ct)
            : [];
        return new SearchResultsDto(messages, people, teams, files, next);
    }

    /// <summary>Text messages the caller may read: chats from where their history starts (and until it ends, after
    /// leaving), channel posts and replies of channels they read.</summary>
    private IQueryable<ChatMessage> Readable() => MessageReading.Readable(db, currentUser.UserId);

    private IQueryable<ChatMessage> Filtered(GlobalSearch request)
    {
        var messages = Readable();
        if (request.From is { } from)
        {
            messages = messages.Where(message => message.SenderId == from);
        }

        if (request.After is { } after)
        {
            messages = messages.Where(message => message.CreatedAt >= after);
        }

        if (request.Before is { } before)
        {
            messages = messages.Where(message => message.CreatedAt < before);
        }

        if (request.MentionsMe)
        {
            var mention = $"[{{\"kind\":\"user\",\"userId\":\"{currentUser.UserId}\"}}]";
            messages = messages.Where(message => message.Mentions != null && EF.Functions.JsonContains(message.Mentions, mention));
        }

        if (request.HasFile)
        {
            messages = messages.Where(message => db.Attachments.Any(attachment => attachment.MessageId == message.Id));
        }

        if (request.FileType is { } type)
        {
            var withType = BlueChat.Application.Features.Chat.SearchFileTypes.MessagesWith(db.Attachments, db, type);
            messages = messages.Where(message => withType.Contains(message.Id));
        }

        // "hide messages about apps and bots" (T-710): nothing sent through an app or by a bot.
        if (request.HideApps)
        {
            messages = messages.Where(message => message.Via == null && !message.ByApp
                && !db.Users.Any(user => user.Id == message.SenderId && user.BotId != null));
        }

        // Posts whose subject has the words (T-709): the post itself, not its replies.
        if (!string.IsNullOrWhiteSpace(request.Subject))
        {
            var subject = LikePattern.Contains(request.Subject.Trim());
            messages = messages.Where(message => message.Sequence == 1 && db.Conversations.Any(conversation => conversation.Id == message.ConversationId
                && conversation.Type == ConversationType.ChannelThread && conversation.Title != null
                && EF.Functions.Like(BlueChatDbContext.Fold(conversation.Title), BlueChatDbContext.Fold(subject), LikePattern.EscapeCharacter)));
        }

        // One chat (T-709: "In:" a group chat's name); the reading rule above still decides what of it the caller sees.
        if (request.ChatId is { } chat)
        {
            messages = messages.Where(message => message.ConversationId == chat);
        }

        // One team's channels, or one channel (posts and replies): what the caller reads there, as everywhere.
        if (request.TeamId is { } team)
        {
            var channel = request.ChannelId;
            messages = messages.Where(message => db.Conversations.Any(conversation => conversation.Id == message.ConversationId && conversation.TeamId == team
                && (channel == null || conversation.ChannelId == channel)));
        }

        return messages;
    }

    private async Task<IReadOnlyList<MessageHitDto>> MessagesAsync(GlobalSearch request, string query, string pattern, int take, CancellationToken ct)
    {
        var messages = Filtered(request);
        if (query.Length > 0)
        {
            // Its own words, or what it carries (BUG-302): a forwarded copy, a card, a poll's answers, the post's subject. A union of ids, not
            // an OR, keeps the trigram index on the text in use; the rest is looked for only in the conversations the caller has.
            var channels = ChannelReaders.Readable(db, currentUser.UserId);
            var mine = db.ConversationMembers.Where(member => member.UserId == currentUser.UserId).Select(member => member.ConversationId)
                .Concat(db.Conversations.Where(conversation => conversation.Type == ConversationType.ChannelThread
                    && channels.Any(channel => channel.Id == conversation.ChannelId)).Select(conversation => conversation.Id));
            var subjects = CarriedContent.Subjects(db.Conversations, pattern).Select(conversation => conversation.Id);
            var found = db.Messages
                .Where(message => EF.Functions.Like(BlueChatDbContext.Fold(message.BodyText), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter))
                .Select(message => message.Id)
                .Union(CarriedContent.InCopiesAndCards(db, query).Where(message => mine.Contains(message.ConversationId)).Select(message => message.Id))
                .Union(CarriedContent.Polls(db, query).Where(poll => mine.Contains(poll.ConversationId)).Select(poll => poll.MessageId))
                .Union(db.Messages.Where(message => message.Sequence == 1 && subjects.Contains(message.ConversationId)).Select(message => message.Id));
            messages = messages.Where(message => found.Contains(message.Id));
        }

        if (SearchCursor.Parse(request.Cursor) is { } after)
        {
            messages = messages.Where(message => message.CreatedAt < after.At || (message.CreatedAt == after.At && message.Id.CompareTo(after.MessageId) < 0));
        }

        var rows = await (from message in messages.AsNoTracking()
                          join conversation in db.Conversations.AsNoTracking() on message.ConversationId equals conversation.Id
                          orderby message.CreatedAt descending, message.Id descending
                          select new
                          {
                              message.Id, message.ConversationId, message.Sequence, conversation.TeamId, conversation.ChannelId, message.SenderId, message.BodyText, message.ForwardedFrom, message.CreatedAt,
                              Sender = message.GuestName ?? db.Users.Where(user => user.Id == message.SenderId).Select(user => user.DisplayName).FirstOrDefault(),
                              Team = db.Teams.Where(team => team.Id == conversation.TeamId).Select(team => team.Name).FirstOrDefault(),
                              Channel = db.Channels.Where(channel => channel.Id == conversation.ChannelId).Select(channel => channel.Name).FirstOrDefault(),
                              conversation.Title,
                          }).Take(take).ToListAsync(ct);
        var unnamed = await BlueChat.Application.Features.Chat.ConversationNames.OfAsync(db, currentUser.UserId,
            rows.Where(row => row.ChannelId is null && row.Title is null).Select(row => row.ConversationId).Distinct().ToList(), ct);
        return rows.Select(row => new MessageHitDto(row.Id, row.ConversationId, row.Sequence, row.TeamId, row.ChannelId,
            row.ChannelId is null ? null : row.ConversationId, row.SenderId, row.Sender,
            Shown(row.BodyText, row.ForwardedFrom, row.ChannelId is null ? null : row.Title), row.CreatedAt,
            row.ChannelId is not null ? $"{row.Team} · {row.Channel}" : row.Title ?? unnamed.GetValueOrDefault(row.ConversationId))).ToList();
    }

    /// <summary>A hit's text: the message's own, then the copies it forwards with their writer; a post with neither shows its subject.</summary>
    private static string Shown(string text, string? forwarded, string? subject)
    {
        var copies = CarriedCopy.Read(forwarded).Select(copy => (copy.SenderName is { } writer ? writer + ": " : "")
            + string.Join(" · ", new[] { copy.Subject, copy.BodyText }.Where(part => !string.IsNullOrEmpty(part)))).ToList();
        if (copies.Count == 0)
        {
            return text.Length > 0 ? Cut(text, 300) : subject ?? "";
        }

        return string.Join(" · ", copies.Select(copy => Cut(copy, 200)).Prepend(Cut(text, 100)).Where(part => part.Length > 0));
        static string Cut(string value, int length) => value.Length > length ? value[..length] + "…" : value;
    }

    private async Task<IReadOnlyList<FileHitDto>> FilesAsync(GlobalSearch request, string query, string pattern, int take, CancellationToken ct)
    {
        var messages = Filtered(request with { HasFile = false });
        // Plain values in the query (no member of a null cursor to evaluate).
        var cursor = SearchCursor.Parse(request.Cursor);
        var paged = cursor is not null;
        var (at, lastMessage, lastFile) = cursor is null ? (DateTimeOffset.MinValue, Guid.Empty, Guid.Empty) : (cursor.At, cursor.MessageId, cursor.FileId);
        var rows = await (from attachment in db.Attachments.AsNoTracking()
                          join file in db.Files.AsNoTracking() on attachment.FileId equals file.Id
                          join message in messages on attachment.MessageId equals message.Id
                          join conversation in db.Conversations.AsNoTracking() on message.ConversationId equals conversation.Id
                          where query.Length == 0 || EF.Functions.Like(BlueChatDbContext.Fold(file.Name), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter)
                          where !paged || message.CreatedAt < at
                              || (message.CreatedAt == at && (message.Id.CompareTo(lastMessage) < 0 || (message.Id == lastMessage && file.Id.CompareTo(lastFile) > 0)))
                          orderby message.CreatedAt descending, message.Id descending, file.Id
                          select new
                          {
                              file.Id, file.Name, file.Size, file.ContentType, file.Inline, MessageId = message.Id, message.ConversationId, message.Sequence,
                              conversation.TeamId, conversation.ChannelId, message.CreatedAt,
                              Team = db.Teams.Where(team => team.Id == conversation.TeamId).Select(team => team.Name).FirstOrDefault(),
                              Channel = db.Channels.Where(channel => channel.Id == conversation.ChannelId).Select(channel => channel.Name).FirstOrDefault(),
                              conversation.Title,
                          }).Take(take).ToListAsync(ct);
        var unnamed = await BlueChat.Application.Features.Chat.ConversationNames.OfAsync(db, currentUser.UserId,
            rows.Where(row => row.ChannelId is null && row.Title is null).Select(row => row.ConversationId).Distinct().ToList(), ct);
        return rows.Select(row => new FileHitDto(row.Id, row.Name, row.Size, row.MessageId, row.ConversationId, row.Sequence, row.TeamId, row.ChannelId,
            row.CreatedAt, row.ChannelId is not null ? $"{row.Team} · {row.Channel}" : row.Title ?? unnamed.GetValueOrDefault(row.ConversationId), row.ContentType, row.Inline)).ToList();
    }

    /// <summary>Teams the caller is in, and channels they read, by name.</summary>
    private async Task<IReadOnlyList<ChannelHitDto>> TeamsAsync(string pattern, int take, CancellationToken ct)
    {
        var teams = await (from member in db.TeamMembers.AsNoTracking()
                           join team in db.Teams.AsNoTracking() on member.TeamId equals team.Id
                           where member.UserId == currentUser.UserId
                               && EF.Functions.Like(BlueChatDbContext.Fold(team.Name), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter)
                           orderby team.Name, team.Id
                           select new ChannelHitDto(team.Id, team.Name, null, null)).Take(take).ToListAsync(ct);
        var channels = await (from channel in ChannelReaders.Readable(db, currentUser.UserId).AsNoTracking()
                              join team in db.Teams.AsNoTracking() on channel.TeamId equals team.Id
                              where EF.Functions.Like(BlueChatDbContext.Fold(channel.Name), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter)
                              orderby channel.Name, channel.Id
                              select new ChannelHitDto(team.Id, team.Name, channel.Id, channel.Name)).Take(take).ToListAsync(ct);
        return teams.Concat(channels).Take(take).ToList();
    }
}

/// <summary>Text messages someone may read: chats from where their history starts (and until it ends, after leaving),
/// channel posts and replies of channels they read. One rule for search and the Files screen.</summary>
public static class MessageReading
{
    public static IQueryable<ChatMessage> Readable(BlueChatDbContext db, Guid userId)
    {
        var channels = ChannelReaders.Readable(db, userId);
        return db.Messages.Where(message => message.DeletedAt == null && message.Kind == MessageKind.Text
            && db.Conversations.Any(conversation => conversation.Id == message.ConversationId
                && (conversation.Type == ConversationType.ChannelThread
                    ? channels.Any(channel => channel.Id == conversation.ChannelId)
                    : db.ConversationMembers.Any(member => member.ConversationId == conversation.Id && member.UserId == userId
                        && message.Sequence >= member.HistoryFromSequence
                        && (member.HistoryToSequence == null || message.Sequence <= member.HistoryToSequence)))));
    }
}
