using BlueChat.Application.Features.Chat;
using BlueChat.Application.Features.Meetings;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Localization;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Common;

/// <summary>
/// Hidden attendee names in the meeting chat (T-508): whatever a chat request answers with — messages, a page of them, pins, saved
/// messages, the member lists, the chat list's last sender — goes through the reader's <see cref="NameMask"/> on the way out, so no
/// handler can forget it. Most chats are no meeting's with hidden names, and pass through untouched.
/// </summary>
public sealed class NameMaskBehavior<TRequest, TResponse>(NameMasks masks, BlueChatDbContext db, ICurrentUser currentUser)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        var response = await next(cancellationToken);
        // Organisation-wide reads by an application (compliance, export) are not a person in the meeting.
        if (!currentUser.IsResolved || currentUser.UserId == Guid.Empty
            || request is GetChatMessage { AsOrganisation: true } or GetPinnedMessage { AsOrganisation: true })
        {
            return response;
        }

        object? masked = response switch
        {
            MessageDto message => (await ApplyAsync([message], cancellationToken))[0],
            MessagePageDto page => page with { Messages = await ApplyAsync(page.Messages, cancellationToken) },
            MessageChangesDto changes => changes with { Messages = await ApplyAsync(changes.Messages, cancellationToken) },
            IReadOnlyList<MessageDto> messages => await ApplyAsync(messages, cancellationToken),
            PinnedMessageDto pinned => pinned with { Message = (await ApplyAsync([pinned.Message], cancellationToken))[0] },
            IReadOnlyList<SavedMessageDto> saved => await ApplyAsync(saved, cancellationToken),
            IReadOnlyList<ConversationMemberDto> members when request is GetConversationMembers asked =>
                await MembersAsync(asked.ConversationId, members, cancellationToken),
            IReadOnlyList<FormerMemberDto> former when request is GetFormerConversationMembers asked =>
                await FormerAsync(asked.ConversationId, former, cancellationToken),
            IReadOnlyList<ConversationDto> chats => await ChatsAsync(chats, cancellationToken),
            IReadOnlyList<BlueChat.Application.Features.Activity.ActivityItemDto> feed => await FeedAsync(feed, cancellationToken),
            IReadOnlyList<Guid> readers when request is GetReadBy asked => await ReadersAsync(asked.ConversationId, readers, cancellationToken),
            _ => null,
        };
        return masked is TResponse result ? result : response;
    }

    private Task<NameMask> MaskFor(Guid conversationId, CancellationToken ct) => masks.ForAsync(conversationId, currentUser.UserId, ct);

    /// <summary>The meeting chats among <paramref name="conversationIds"/> that hide attendee names: usually none, in one query.</summary>
    private async Task<HashSet<Guid>> HidingAsync(IEnumerable<Guid> conversationIds, CancellationToken ct)
    {
        var ids = conversationIds.Distinct().ToList();
        return [.. await db.Meetings.AsNoTracking().IgnoreQueryFilters()
            .Where(m => ids.Contains(m.ConversationId) && m.NameMaskKey != null && m.DeletedAt == null).Select(m => m.ConversationId).ToListAsync(ct)];
    }

    private async Task<IReadOnlyList<MessageDto>> ApplyAsync(IReadOnlyList<MessageDto> messages, CancellationToken ct)
    {
        var hiding = await HidingAsync(messages.Select(m => m.ConversationId), ct);
        if (hiding.Count == 0)
        {
            return messages;
        }

        var found = new Dictionary<Guid, NameMask>();
        var result = new List<MessageDto>(messages.Count);
        foreach (var message in messages)
        {
            if (!hiding.Contains(message.ConversationId))
            {
                result.Add(message);
                continue;
            }

            if (!found.TryGetValue(message.ConversationId, out var mask))
            {
                found[message.ConversationId] = mask = await MaskFor(message.ConversationId, ct);
            }

            result.Add(mask.Apply(message));
        }

        return await QuotesAsync(result, found, ct);
    }

    /// <summary>
    /// A reply's quote of a message mentioning a hidden attendee (T-510): its preview names only an attendee, from the quoted message's own
    /// mentions, read in one query.
    /// </summary>
    private async Task<IReadOnlyList<MessageDto>> QuotesAsync(List<MessageDto> messages, Dictionary<Guid, NameMask> masks, CancellationToken ct)
    {
        var quoted = messages.Where(m => m.ReplyTo is not null && masks.TryGetValue(m.ConversationId, out var mask) && mask.Active)
            .Select(m => m.ReplyTo!.Id).Distinct().ToList();
        if (quoted.Count == 0)
        {
            return messages;
        }

        var sources = await db.Messages.AsNoTracking().Where(m => quoted.Contains(m.Id) && m.Mentions != null)
            .Select(m => new { m.Id, m.BodyHtml, m.Mentions }).ToDictionaryAsync(m => m.Id, ct);
        if (sources.Count == 0)
        {
            return messages;
        }

        var label = JsonStringLocalizerFactory.Get("chat.hiddenAttendee", System.Globalization.CultureInfo.CurrentUICulture);
        return [.. messages.Select(message =>
        {
            if (message.ReplyTo is not { } quote || !sources.TryGetValue(quote.Id, out var source) || !masks.TryGetValue(message.ConversationId, out var mask))
            {
                return message;
            }

            var (html, text) = (source.BodyHtml, quote.Preview);
            foreach (var named in MessageViews.ReadMentions(source.Mentions).Select(m => m.UserId).OfType<Guid>().Distinct().Where(mask.Hides))
            {
                (html, text) = MentionMasking.Hide(html, text, named, mask.Id(named), label);
            }

            return message with { ReplyTo = quote with { Preview = text } };
        })];
    }

    private async Task<IReadOnlyList<SavedMessageDto>> ApplyAsync(IReadOnlyList<SavedMessageDto> saved, CancellationToken ct)
    {
        var masked = await ApplyAsync([.. saved.Select(s => s.Message)], ct);
        return [.. saved.Select((s, i) => s with { Message = masked[i] })];
    }

    /// <summary>Hidden attendees stay in the list, as their stand-in id with no name or address: their messages still read as theirs.</summary>
    private async Task<IReadOnlyList<ConversationMemberDto>> MembersAsync(Guid conversationId, IReadOnlyList<ConversationMemberDto> members, CancellationToken ct)
    {
        var mask = await MaskFor(conversationId, ct);
        return !mask.Active ? members : [.. members.Select(m => mask.Hides(m.UserId) ? m with { UserId = mask.Id(m.UserId), DisplayName = "", Email = null } : m)];
    }

    private async Task<IReadOnlyList<FormerMemberDto>> FormerAsync(Guid conversationId, IReadOnlyList<FormerMemberDto> former, CancellationToken ct)
    {
        var mask = await MaskFor(conversationId, ct);
        return !mask.Active ? former : [.. former.Select(m => mask.Hides(m.UserId) ? m with { UserId = mask.Id(m.UserId), DisplayName = "" } : m)];
    }

    private async Task<IReadOnlyList<Guid>> ReadersAsync(Guid conversationId, IReadOnlyList<Guid> readers, CancellationToken ct)
    {
        var mask = await MaskFor(conversationId, ct);
        return !mask.Active ? readers : [.. readers.Select(mask.Id)];
    }

    /// <summary>
    /// The activity feed (T-509): a hidden attendee's stand-in as actor is named "Attendee", and a preview mentioning a hidden attendee
    /// names only an attendee.
    /// </summary>
    private async Task<IReadOnlyList<BlueChat.Application.Features.Activity.ActivityItemDto>> FeedAsync(
        IReadOnlyList<BlueChat.Application.Features.Activity.ActivityItemDto> feed, CancellationToken ct)
    {
        var hiding = await HidingAsync(feed.Where(item => item.ConversationId is not null).Select(item => item.ConversationId!.Value), ct);
        if (hiding.Count == 0)
        {
            return feed;
        }

        var label = JsonStringLocalizerFactory.Get("chat.hiddenAttendee", System.Globalization.CultureInfo.CurrentUICulture);
        var found = new Dictionary<Guid, NameMask>();
        var result = new List<BlueChat.Application.Features.Activity.ActivityItemDto>(feed.Count);
        foreach (var item in feed)
        {
            if (item.ConversationId is not { } chat || !hiding.Contains(chat))
            {
                result.Add(item);
                continue;
            }

            if (!found.TryGetValue(chat, out var mask))
            {
                found[chat] = mask = await MaskFor(chat, ct);
            }

            var shown = item.ActorId is not null && item.ActorName is null ? item with { ActorName = label } : item;
            if (mask.Active && shown.Preview is { } preview && shown.MessageId is { } messageId)
            {
                var message = await db.Messages.AsNoTracking().Where(m => m.Id == messageId).Select(m => new { m.BodyHtml, m.Mentions }).FirstOrDefaultAsync(ct);
                var (html, text) = (message?.BodyHtml ?? "", preview);
                foreach (var named in MessageViews.ReadMentions(message?.Mentions).Select(m => m.UserId).OfType<Guid>().Distinct().Where(mask.Hides))
                {
                    (html, text) = MentionMasking.Hide(html, text, named, mask.Id(named), label);
                }

                shown = shown with { Preview = text };
            }

            result.Add(shown);
        }

        return result;
    }

    private async Task<IReadOnlyList<ConversationDto>> ChatsAsync(IReadOnlyList<ConversationDto> chats, CancellationToken ct)
    {
        var hiding = await HidingAsync(chats.Where(c => c.LastSenderId is not null).Select(c => c.Id), ct);
        if (hiding.Count == 0)
        {
            return chats;
        }

        var result = new List<ConversationDto>(chats.Count);
        foreach (var chat in chats)
        {
            var mask = hiding.Contains(chat.Id) ? await MaskFor(chat.Id, ct) : NameMask.None;
            result.Add(chat.LastSenderId is { } sender && mask.Hides(sender) ? chat with { LastSenderId = mask.Id(sender), LastSenderName = "" } : chat);
        }

        return result;
    }
}
