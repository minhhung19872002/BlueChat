using System.Buffers.Text;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>
/// The messages of every chat a person is in, new or changed since the application last asked (T-215, docs/00 D89). Microsoft Graph
/// "chatMessage: delta" (learn.microsoft.com/graph/api/chatmessage-delta, updated 2025-11-01, read 2026-12-13):
/// <c>GET /users/{id}/chats/getAllMessages/delta</c>, application permissions only (Chat.Read.All); "$top … The upper limit is 50";
/// "$filter … only lastModifiedDateTime, and only the gt operator"; "Delta only returns messages within the last eight months";
/// replies are not included (chats have none). A round pages with <c>nextLink</c> and ends with a <c>deltaLink</c>, which later returns
/// only what was "added or changed since". Deleted messages come back with their deletion, like any change. What the person may read is
/// what is returned (their window of each chat, including chats they have left).
/// </summary>
public sealed record GetUserChatMessagesDelta(Guid UserId, int? Top, DateTimeOffset? ModifiedAfter, string? SkipToken, string? DeltaToken)
    : IRequest<OrganisationMessagePageDto>;

/// <summary>
/// Every message of the chats a person is in (Graph "chats: getAllMessages", learn.microsoft.com/graph/api/chats-getallmessages, updated
/// 2026-11-07, read 2026-12-13: <c>GET /users/{id}/chats/getAllMessages</c>, application only; "$filter" on a <c>lastModifiedDateTime</c>
/// range; system event messages included), page by page.
/// </summary>
public sealed record GetUserChatMessages(Guid UserId, int? Top, DateTimeOffset? ModifiedAfter, DateTimeOffset? ModifiedBefore, string? SkipToken)
    : IRequest<OrganisationMessagePageDto>;

/// <summary>
/// Every message of every channel of a team, replies included (Graph "channel: getAllMessages", learn.microsoft.com/graph/api/channel-getallmessages,
/// updated 2026-09-05, read 2026-12-13: <c>GET /teams/{id}/channels/getAllMessages</c>, application only (ChannelMessage.Read.All);
/// "all the messages in all the public and private channels"; "$filter" only on a <c>lastModifiedDateTime</c> range), page by page.
/// </summary>
/// <remarks>With <see cref="ChannelId"/>, one channel's (Graph "List channel messages" with application ChannelMessage.Read.All,
/// learn.microsoft.com/graph/api/channel-list-messages, read 2026-12-13); replies are included here too, beside their posts. With
/// <see cref="PostId"/> as well, only that post's replies (Graph "List replies", chatmessage-list-replies, read 2026-12-13).</remarks>
public sealed record GetTeamChannelMessages(Guid TeamId, int? Top, DateTimeOffset? ModifiedAfter, DateTimeOffset? ModifiedBefore, string? SkipToken,
    Guid? ChannelId = null, Guid? PostId = null) : IRequest<OrganisationMessagePageDto>;

public sealed record OrganisationMessagePageDto(IReadOnlyList<MessageDto> Value, string? NextToken, string? DeltaToken);

public static class MessagePaging
{
    public const int MaxTop = 50;

    /// <summary>Where a page or round stands: after this (time, id), up to this time, for this person or team.</summary>
    internal sealed record Cursor(long After, Guid AfterId, long UpTo, Guid Owner);

    /// <summary>"gt" is strict: a message changed exactly at the time given is not after it.</summary>
    internal static Guid AfterOf(DateTimeOffset? after) => after is null ? Guid.Empty : Guid.AllBitsSet;

    /// <summary>"lt" is strict: up to just before the time given.</summary>
    internal static long UpToOf(DateTimeOffset? before, TimeProvider clock) => before is { } at ? at.UtcTicks - 1 : clock.GetUtcNow().UtcTicks;

    internal static string Write(Cursor cursor) => Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(cursor));

    internal static Cursor Read(string token, Guid owner)
    {
        try
        {
            var cursor = JsonSerializer.Deserialize<Cursor>(Base64Url.DecodeFromChars(token));
            if (cursor is not null && cursor.Owner == owner)
            {
                return cursor;
            }
        }
        catch (Exception error) when (error is FormatException or JsonException)
        {
        }

        throw AppException.BadRequest("delta_token_invalid");
    }

    internal sealed class Row
    {
        public required ChatMessage Message { get; init; }

        public long From { get; init; }

        public long? To { get; init; }
    }

    /// <summary>Before anything BlueChat holds: the start of a list without a filter.</summary>
    internal static readonly long Beginning = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero).UtcTicks;

    /// <summary>One page of <paramref name="rows"/> after the cursor, oldest change first, shown within each row's read window.</summary>
    internal static async Task<(IReadOnlyList<MessageDto> Value, Cursor? Next)> PageAsync(BlueChatDbContext db, IQueryable<Row> rows, Cursor cursor, int top,
        CancellationToken ct)
    {
        var after = new DateTimeOffset(cursor.After, TimeSpan.Zero);
        var upTo = new DateTimeOffset(cursor.UpTo, TimeSpan.Zero);
        var afterId = cursor.AfterId;
        var found = await rows.Where(r => r.Message.UpdatedAt <= upTo
                && (r.Message.UpdatedAt > after || (r.Message.UpdatedAt == after && r.Message.Id.CompareTo(afterId) > 0)))
            .OrderBy(r => r.Message.UpdatedAt).ThenBy(r => r.Message.Id).Take(top + 1).ToListAsync(ct);
        var page = found.Take(top).ToList();
        var windows = page.GroupBy(r => r.Message.ConversationId).ToDictionary(g => g.Key, g => new MessageViews.ReadWindow(g.First().From, g.First().To));
        var views = await MessageViews.LoadAsync(db, page.Select(r => r.Message).ToList(), ct, windows);
        var next = found.Count > top ? cursor with { After = page[^1].Message.UpdatedAt.UtcTicks, AfterId = page[^1].Message.Id } : null;
        return (views.Select(SendMessageHandler.ToDto).ToList(), next);
    }

    /// <summary>The messages a person may read in their chats (not channel posts), the purged left out.</summary>
    internal static IQueryable<Row> PersonsChats(BlueChatDbContext db, Guid userId) =>
        from message in db.Messages.AsNoTracking()
        join member in db.ConversationMembers.AsNoTracking() on message.ConversationId equals member.ConversationId
        join conversation in db.Conversations.AsNoTracking() on message.ConversationId equals conversation.Id
        where member.UserId == userId && conversation.Type != ConversationType.ChannelThread && message.PurgedAt == null
              && message.Sequence >= member.HistoryFromSequence && (member.HistoryToSequence == null || message.Sequence <= member.HistoryToSequence)
        select new Row { Message = message, From = member.HistoryFromSequence, To = member.HistoryToSequence };

    internal static async Task RequirePersonAsync(BlueChatDbContext db, Guid userId, CancellationToken ct)
    {
        if (!await db.Users.AnyAsync(u => u.Id == userId && u.ExternalTenantId == null && u.BotId == null && u.ApplicationClientId == null, ct))
        {
            throw AppException.NotFound("user_not_found");
        }
    }
}

public sealed class GetUserChatMessagesDeltaValidator : AbstractValidator<GetUserChatMessagesDelta>
{
    public GetUserChatMessagesDeltaValidator()
    {
        RuleFor(r => r.Top).InclusiveBetween(1, MessagePaging.MaxTop).When(r => r.Top is not null);
        RuleFor(r => r).Must(r => r.SkipToken is null || r.DeltaToken is null).WithErrorCode("delta_token_invalid");
    }
}

public sealed class GetUserChatMessagesValidator : AbstractValidator<GetUserChatMessages>
{
    public GetUserChatMessagesValidator() => RuleFor(r => r.Top).InclusiveBetween(1, MessagePaging.MaxTop).When(r => r.Top is not null);
}

public sealed class GetTeamChannelMessagesValidator : AbstractValidator<GetTeamChannelMessages>
{
    public GetTeamChannelMessagesValidator() => RuleFor(r => r.Top).InclusiveBetween(1, MessagePaging.MaxTop).When(r => r.Top is not null);
}

public sealed class GetUserChatMessagesDeltaHandler(BlueChatDbContext db, TimeProvider clock) : IRequestHandler<GetUserChatMessagesDelta, OrganisationMessagePageDto>
{
    /// <summary>How far back a round reaches ("within the last eight months").</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(243);

    /// <summary>A round stops short of the last few seconds, so a change still being saved is not skipped: it comes in the next round.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(5);

    public async Task<OrganisationMessagePageDto> Handle(GetUserChatMessagesDelta request, CancellationToken ct)
    {
        await MessagePaging.RequirePersonAsync(db, request.UserId, ct);
        return await RoundAsync(db, clock, MessagePaging.PersonsChats(db, request.UserId), request.UserId, request.Top, request.ModifiedAfter,
            request.SkipToken, request.DeltaToken, ct);
    }

    /// <summary>One page of a delta round over <paramref name="rows"/>, for <paramref name="owner"/> (a person or a channel).</summary>
    internal static async Task<OrganisationMessagePageDto> RoundAsync(BlueChatDbContext db, TimeProvider clock, IQueryable<MessagePaging.Row> rows,
        Guid owner, int? top, DateTimeOffset? modifiedAfter, string? skipToken, string? deltaToken, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var oldest = (now - Window).UtcTicks;
        MessagePaging.Cursor cursor;
        if ((skipToken ?? deltaToken) is { } token)
        {
            cursor = MessagePaging.Read(token, owner);
            if (deltaToken is not null)
            {
                // A new round: from where the last one ended up to (nearly) now.
                cursor = cursor with { UpTo = (now - Settle).UtcTicks };
            }
        }
        else
        {
            cursor = new MessagePaging.Cursor(modifiedAfter?.UtcTicks ?? oldest, MessagePaging.AfterOf(modifiedAfter), (now - Settle).UtcTicks, owner);
        }

        if (cursor.After < oldest)
        {
            cursor = cursor with { After = oldest, AfterId = Guid.Empty };
        }

        var (value, next) = await MessagePaging.PageAsync(db, rows, cursor, top ?? MessagePaging.MaxTop, ct);
        // The round is complete without a next page: the next one starts after everything up to its end.
        return next is not null
            ? new OrganisationMessagePageDto(value, MessagePaging.Write(next), null)
            : new OrganisationMessagePageDto(value, null, MessagePaging.Write(cursor with { After = cursor.UpTo, AfterId = Guid.AllBitsSet }));
    }
}

/// <summary>
/// The posts of one channel, new or changed since the application last asked (Graph "chatMessage: delta" for a channel,
/// <c>GET /teams/{id}/channels/{id}/messages/delta</c>, learn.microsoft.com/graph/api/chatmessage-delta, read 2026-12-13: "Retrieve the list of
/// messages (without the replies) in a channel of a team", application ChannelMessage.Read.All; the same $top, $filter and eight months as
/// chats). A reply's own changes come through the change notifications of its post.
/// </summary>
public sealed record GetChannelMessagesDelta(Guid TeamId, Guid ChannelId, int? Top, DateTimeOffset? ModifiedAfter, string? SkipToken, string? DeltaToken)
    : IRequest<OrganisationMessagePageDto>;

public sealed class GetChannelMessagesDeltaValidator : AbstractValidator<GetChannelMessagesDelta>
{
    public GetChannelMessagesDeltaValidator()
    {
        RuleFor(r => r.Top).InclusiveBetween(1, MessagePaging.MaxTop).When(r => r.Top is not null);
        RuleFor(r => r).Must(r => r.SkipToken is null || r.DeltaToken is null).WithErrorCode("delta_token_invalid");
    }
}

public sealed class GetChannelMessagesDeltaHandler(BlueChatDbContext db, TimeProvider clock) : IRequestHandler<GetChannelMessagesDelta, OrganisationMessagePageDto>
{
    public async Task<OrganisationMessagePageDto> Handle(GetChannelMessagesDelta request, CancellationToken ct)
    {
        if (!await db.Channels.AnyAsync(c => c.Id == request.ChannelId && c.TeamId == request.TeamId, ct))
        {
            throw AppException.NotFound("channel_not_found");
        }

        var rows =
            from message in db.Messages.AsNoTracking()
            join conversation in db.Conversations.AsNoTracking() on message.ConversationId equals conversation.Id
            where conversation.Type == ConversationType.ChannelThread && conversation.ChannelId == request.ChannelId && message.Sequence == 1
                  && message.PurgedAt == null
            select new MessagePaging.Row { Message = message, From = 0, To = null };
        return await GetUserChatMessagesDeltaHandler.RoundAsync(db, clock, rows, request.ChannelId, request.Top, request.ModifiedAfter,
            request.SkipToken, request.DeltaToken, ct);
    }
}

public sealed class GetUserChatMessagesHandler(BlueChatDbContext db, TimeProvider clock) : IRequestHandler<GetUserChatMessages, OrganisationMessagePageDto>
{
    public async Task<OrganisationMessagePageDto> Handle(GetUserChatMessages request, CancellationToken ct)
    {
        await MessagePaging.RequirePersonAsync(db, request.UserId, ct);
        var cursor = request.SkipToken is { } token
            ? MessagePaging.Read(token, request.UserId)
            : new MessagePaging.Cursor(request.ModifiedAfter?.UtcTicks ?? MessagePaging.Beginning, MessagePaging.AfterOf(request.ModifiedAfter),
                MessagePaging.UpToOf(request.ModifiedBefore, clock), request.UserId);
        var (value, next) = await MessagePaging.PageAsync(db, MessagePaging.PersonsChats(db, request.UserId), cursor,
            request.Top ?? MessagePaging.MaxTop, ct);
        return new OrganisationMessagePageDto(value, next is null ? null : MessagePaging.Write(next), null);
    }
}

public sealed class GetTeamChannelMessagesHandler(BlueChatDbContext db, TimeProvider clock) : IRequestHandler<GetTeamChannelMessages, OrganisationMessagePageDto>
{
    public async Task<OrganisationMessagePageDto> Handle(GetTeamChannelMessages request, CancellationToken ct)
    {
        if (!await db.Teams.AnyAsync(t => t.Id == request.TeamId, ct))
        {
            throw AppException.NotFound("team_not_found");
        }

        if (request.ChannelId is { } one && !await db.Channels.AnyAsync(c => c.Id == one && c.TeamId == request.TeamId, ct))
        {
            throw AppException.NotFound("channel_not_found");
        }

        if (request.PostId is { } post && !await db.Conversations.AnyAsync(c => c.Id == post && c.ChannelId == request.ChannelId
                && c.Type == ConversationType.ChannelThread, ct))
        {
            throw AppException.NotFound("post_not_found");
        }

        var cursor = request.SkipToken is { } token
            ? MessagePaging.Read(token, request.TeamId)
            : new MessagePaging.Cursor(request.ModifiedAfter?.UtcTicks ?? MessagePaging.Beginning, MessagePaging.AfterOf(request.ModifiedAfter),
                MessagePaging.UpToOf(request.ModifiedBefore, clock), request.TeamId);
        // Posts and their replies in the team's channels, public, private and shared: the application reads them whole.
        var rows =
            from message in db.Messages.AsNoTracking()
            join conversation in db.Conversations.AsNoTracking() on message.ConversationId equals conversation.Id
            join channel in db.Channels.AsNoTracking() on conversation.ChannelId equals channel.Id
            where conversation.Type == ConversationType.ChannelThread && channel.TeamId == request.TeamId && message.PurgedAt == null
                && (request.ChannelId == null || channel.Id == request.ChannelId)
                && (request.PostId == null || (conversation.Id == request.PostId && message.Sequence > 1))
            select new MessagePaging.Row { Message = message, From = 0, To = null };
        var (value, next) = await MessagePaging.PageAsync(db, rows, cursor, request.Top ?? MessagePaging.MaxTop, ct);
        return new OrganisationMessagePageDto(value, next is null ? null : MessagePaging.Write(next), null);
    }
}
