using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using BlueChat.Application.Features.Apps;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Localization;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

// Praise (T-537; Microsoft Support "Send Praise to people in Microsoft Teams", read 2026-12-14): from the compose box choose Praise,
// pick a badge, the people it is for, an optional note ("up to 500 characters"), and send it to the chat or the channel. A history
// shows "the praise messages you've sent and received over the last six months". BlueChat's own badges, names and glyphs.

public static class PraiseBadges
{
    /// <summary>Badge key → glyph; the names come from the server's texts (praise.badge.{key}).</summary>
    public static readonly IReadOnlyDictionary<string, string> All = new Dictionary<string, string>
    {
        ["thanks"] = "🙏", ["teamwork"] = "🤝", ["idea"] = "💡", ["helper"] = "🛟",
        ["guide"] = "🧭", ["growth"] = "🌱", ["finisher"] = "🏁", ["kindness"] = "💛",
    };

    public const int MaxRecipients = 20;
    public const int MaxNote = 500;
    public static readonly TimeSpan HistoryFor = TimeSpan.FromDays(183);

    public static string Name(string badge) => JsonStringLocalizerFactory.Get($"praise.badge.{badge}", CultureInfo.CurrentUICulture);
}

/// <summary>Sends praise into a chat (<see cref="ConversationId"/>) or as a new post in a channel (<see cref="TeamId"/>, <see cref="ChannelId"/>).</summary>
public sealed record SendPraise(Guid ClientMessageId, Guid? ConversationId, Guid? TeamId, Guid? ChannelId, string Badge, IReadOnlyList<Guid> RecipientIds,
    string? Note)
    : IRequest<PraiseDto>;

public sealed record PraiseDto(Guid Id, string Badge, Guid SenderId, string? SenderName, IReadOnlyList<PraisePerson> Recipients, string? Note,
    DateTimeOffset At, Guid ConversationId, Guid MessageId, Guid? TeamId, Guid? ChannelId);

public sealed record PraisePerson(Guid UserId, string DisplayName);

/// <summary>Praise I sent and praise I got over the last six months, newest first.</summary>
public sealed record GetPraiseHistory : IRequest<IReadOnlyList<PraiseDto>>;

public sealed class SendPraiseValidator : AbstractValidator<SendPraise>
{
    public SendPraiseValidator()
    {
        RuleFor(r => r.ClientMessageId).NotEmpty().WithErrorCode("praise_invalid");
        RuleFor(r => r.Badge).Must(PraiseBadges.All.ContainsKey).WithErrorCode("praise_invalid");
        RuleFor(r => r.RecipientIds).Must(ids => ids is { Count: > 0 and <= PraiseBadges.MaxRecipients } && ids.Distinct().Count() == ids.Count)
            .WithErrorCode("praise_invalid");
        RuleFor(r => r.Note).MaximumLength(PraiseBadges.MaxNote).WithErrorCode("praise_invalid");
        RuleFor(r => r).Must(r => (r.ConversationId is not null) != (r.TeamId is not null && r.ChannelId is not null)).WithErrorCode("praise_invalid");
    }
}

public sealed class SendPraiseHandler(BlueChatDbContext db, ICurrentUser currentUser, IMediator mediator) : IRequestHandler<SendPraise, PraiseDto>
{
    public async Task<PraiseDto> Handle(SendPraise request, CancellationToken ct)
    {
        var ids = request.RecipientIds.ToList();
        if (ids.Contains(currentUser.UserId))
        {
            throw AppException.BadRequest("praise_invalid");
        }

        // The people it is for read where it goes: members of the chat, readers of the channel.
        List<Guid> readers;
        if (request.ConversationId is { } chat)
        {
            readers = await db.ConversationMembers.AsNoTracking().Where(m => m.ConversationId == chat && m.LeftAt == null && ids.Contains(m.UserId))
                .Select(m => m.UserId).ToListAsync(ct);
        }
        else
        {
            var channelId = request.ChannelId!.Value;
            readers = [];
            foreach (var id in ids)
            {
                if (await ChannelReaders.Readable(db, id).AnyAsync(c => c.Id == channelId && c.TeamId == request.TeamId, ct))
                {
                    readers.Add(id);
                }
            }
        }

        var people = await db.Users.AsNoTracking().Where(u => readers.Contains(u.Id) && u.Status == UserStatus.Active)
            .Select(u => new PraisePerson(u.Id, u.DisplayName)).ToListAsync(ct);
        if (people.Count != ids.Count)
        {
            throw AppException.BadRequest("praise_recipients_invalid");
        }

        people = ids.Select(id => people.Single(p => p.UserId == id)).ToList();
        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        var (card, text) = Card(request.Badge, people, note);
        Guid conversationId, messageId;
        if (request.ConversationId is { } conversation)
        {
            var sent = await mediator.Send(new SendMessage(conversation, request.ClientMessageId, text, MessageImportance.Normal, Card: card), ct);
            (conversationId, messageId) = (sent.ConversationId, sent.Id);
        }
        else
        {
            var post = await mediator.Send(new CreateChannelPost(request.TeamId!.Value, request.ChannelId!.Value, request.ClientMessageId, null, text, null, Card: card), ct);
            (conversationId, messageId) = (post.Post.ConversationId, post.Post.Id);
        }

        // The same send again (a retry): the message is the one already sent, and so is its praise.
        var praise = await db.Praises.FirstOrDefaultAsync(p => p.MessageId == messageId, ct) ?? new Praise
        {
            SenderId = currentUser.UserId, RecipientIds = ids, Badge = request.Badge, Note = note, ConversationId = conversationId, MessageId = messageId,
            TeamId = request.TeamId, ChannelId = request.ChannelId,
        };
        if (db.Entry(praise).State == EntityState.Detached)
        {
            db.Praises.Add(praise);
            await db.SaveChangesAsync(ct);
        }

        var me = await db.Users.AsNoTracking().Where(u => u.Id == currentUser.UserId).Select(u => u.DisplayName).FirstOrDefaultAsync(ct);
        return new PraiseDto(praise.Id, praise.Badge, praise.SenderId, me, people, note, praise.CreatedAt, conversationId, messageId, praise.TeamId, praise.ChannelId);
    }

    /// <summary>The card the chat shows (only elements of BlueChat's card subset), and its text for notifications and search.</summary>
    private static (string Card, string Text) Card(string badge, IReadOnlyList<PraisePerson> people, string? note)
    {
        var name = PraiseBadges.Name(badge);
        var names = string.Join(", ", people.Select(p => p.DisplayName));
        var forWhom = string.Format(CultureInfo.CurrentUICulture, JsonStringLocalizerFactory.Get("praise.for", CultureInfo.CurrentUICulture), names);
        var body = new JsonArray
        {
            new JsonObject { ["type"] = "TextBlock", ["text"] = PraiseBadges.All[badge], ["size"] = "extraLarge", ["horizontalAlignment"] = "center" },
            new JsonObject { ["type"] = "TextBlock", ["text"] = name, ["weight"] = "bolder", ["size"] = "large", ["horizontalAlignment"] = "center" },
            new JsonObject { ["type"] = "TextBlock", ["text"] = forWhom, ["wrap"] = true, ["horizontalAlignment"] = "center" },
        };
        if (note is not null)
        {
            body.Add(new JsonObject { ["type"] = "TextBlock", ["text"] = note, ["wrap"] = true, ["isSubtle"] = true });
        }

        var card = new JsonObject { ["type"] = "AdaptiveCard", ["version"] = "1.5", ["body"] = body };
        var checkedCard = AdaptiveCards.Check(JsonSerializer.SerializeToElement(card)).Json;
        var text = $"{PraiseBadges.All[badge]} {name} — {forWhom}" + (note is null ? "" : $": {note}");
        return (checkedCard, text);
    }
}

public sealed class GetPraiseHistoryHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : IRequestHandler<GetPraiseHistory, IReadOnlyList<PraiseDto>>
{
    public async Task<IReadOnlyList<PraiseDto>> Handle(GetPraiseHistory request, CancellationToken ct)
    {
        var from = clock.GetUtcNow() - PraiseBadges.HistoryFor;
        var me = currentUser.UserId;
        // Still there to read: the message is not deleted.
        var rows = await db.Praises.AsNoTracking()
            .Where(p => p.CreatedAt > from && (p.SenderId == me || p.RecipientIds.Contains(me))
                && db.Messages.Any(m => m.Id == p.MessageId && m.DeletedAt == null))
            .OrderByDescending(p => p.CreatedAt).Take(200).ToListAsync(ct);
        var ids = rows.SelectMany(p => p.RecipientIds.Append(p.SenderId)).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        return rows.Select(p => new PraiseDto(p.Id, p.Badge, p.SenderId, names.GetValueOrDefault(p.SenderId),
            p.RecipientIds.Where(names.ContainsKey).Select(id => new PraisePerson(id, names[id])).ToList(), p.Note, p.CreatedAt, p.ConversationId, p.MessageId,
            p.TeamId, p.ChannelId)).ToList();
    }
}
