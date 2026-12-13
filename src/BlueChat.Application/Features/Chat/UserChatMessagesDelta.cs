using System.Buffers.Text;
using System.Text;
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
    : IRequest<UserChatMessagesDeltaDto>;

public sealed record UserChatMessagesDeltaDto(IReadOnlyList<MessageDto> Value, string? NextToken, string? DeltaToken);

public sealed class GetUserChatMessagesDeltaValidator : AbstractValidator<GetUserChatMessagesDelta>
{
    public const int MaxTop = 50;

    public GetUserChatMessagesDeltaValidator()
    {
        RuleFor(r => r.Top).InclusiveBetween(1, MaxTop).When(r => r.Top is not null);
        RuleFor(r => r).Must(r => r.SkipToken is null || r.DeltaToken is null).WithErrorCode("delta_token_invalid");
    }
}

public sealed class GetUserChatMessagesDeltaHandler(BlueChatDbContext db, TimeProvider clock)
    : IRequestHandler<GetUserChatMessagesDelta, UserChatMessagesDeltaDto>
{
    /// <summary>How far back a round reaches ("within the last eight months").</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(243);

    /// <summary>A round stops short of the last few seconds, so a change still being saved is not skipped: it comes in the next round.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(5);

    private sealed record Cursor(long After, Guid AfterId, long UpTo, Guid User);

    public async Task<UserChatMessagesDeltaDto> Handle(GetUserChatMessagesDelta request, CancellationToken ct)
    {
        if (!await db.Users.AnyAsync(u => u.Id == request.UserId && u.ExternalTenantId == null && u.BotId == null && u.ApplicationClientId == null, ct))
        {
            throw AppException.NotFound("user_not_found");
        }

        var now = clock.GetUtcNow();
        var oldest = now - Window;
        Cursor cursor;
        if ((request.SkipToken ?? request.DeltaToken) is { } token)
        {
            cursor = Read(token, request.UserId);
            if (request.DeltaToken is not null)
            {
                // A new round: from where the last one ended up to (nearly) now.
                cursor = cursor with { UpTo = (now - Settle).UtcTicks };
            }
        }
        else
        {
            var from = request.ModifiedAfter is { } modified && modified > oldest ? modified : oldest;
            cursor = new Cursor(from.UtcTicks, Guid.Empty, (now - Settle).UtcTicks, request.UserId);
        }

        var after = new DateTimeOffset(Math.Max(cursor.After, oldest.UtcTicks), TimeSpan.Zero);
        var upTo = new DateTimeOffset(cursor.UpTo, TimeSpan.Zero);
        var afterId = cursor.AfterId;
        var top = request.Top ?? GetUserChatMessagesDeltaValidator.MaxTop;
        var rows = await (
                from message in db.Messages.IgnoreQueryFilters().AsNoTracking()
                join member in db.ConversationMembers.AsNoTracking() on message.ConversationId equals member.ConversationId
                join conversation in db.Conversations.AsNoTracking() on message.ConversationId equals conversation.Id
                where member.UserId == request.UserId && conversation.Type != ConversationType.ChannelThread
                      && message.TenantId == member.TenantId && message.PurgedAt == null
                      && message.Sequence >= member.HistoryFromSequence && (member.HistoryToSequence == null || message.Sequence <= member.HistoryToSequence)
                      && message.UpdatedAt <= upTo && (message.UpdatedAt > after || (message.UpdatedAt == after && message.Id.CompareTo(afterId) > 0))
                orderby message.UpdatedAt, message.Id
                select new { Message = message, member.HistoryFromSequence, member.HistoryToSequence })
            .Take(top + 1).ToListAsync(ct);
        var page = rows.Take(top).ToList();
        var windows = page.GroupBy(r => r.Message.ConversationId)
            .ToDictionary(g => g.Key, g => new MessageViews.ReadWindow(g.First().HistoryFromSequence, g.First().HistoryToSequence));
        var views = await MessageViews.LoadAsync(db, page.Select(r => r.Message).ToList(), ct, windows);
        var value = views.Select(SendMessageHandler.ToDto).ToList();
        if (rows.Count > top)
        {
            var last = page[^1].Message;
            return new UserChatMessagesDeltaDto(value, Write(cursor with { After = last.UpdatedAt.UtcTicks, AfterId = last.Id }), null);
        }

        // The round is complete: the next one starts after everything up to its end.
        return new UserChatMessagesDeltaDto(value, null, Write(cursor with { After = cursor.UpTo, AfterId = Guid.AllBitsSet }));
    }

    private static string Write(Cursor cursor) => Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(cursor));

    private static Cursor Read(string token, Guid user)
    {
        try
        {
            var cursor = JsonSerializer.Deserialize<Cursor>(Base64Url.DecodeFromChars(token));
            if (cursor is not null && cursor.User == user)
            {
                return cursor;
            }
        }
        catch (Exception error) when (error is FormatException or JsonException)
        {
        }

        throw AppException.BadRequest("delta_token_invalid");
    }
}
