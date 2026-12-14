using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using BlueChat.Application.Features.Calls;
using BlueChat.Application.Features.Chat;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Localization;
using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// Hidden attendee names in the meeting chat (T-508; Microsoft Support "Hide attendee names in Microsoft Teams meetings and webinars",
/// read 2026-12-14: "Attendees can't see names and details of other attendees", "Attendees can still participate in chat"). For an
/// attendee reading the chat, every other attendee stands in as an id derived from the meeting's secret key, the same in messages,
/// reactions, quotes and the member list, so the chat still reads as a conversation while no name or real id reaches them.
/// Organisers, co-organisers and presenters keep their own ids and names, and see everyone's.
/// </summary>
public sealed class NameMask
{
    public static readonly NameMask None = new(null, Guid.Empty, _ => true);

    private readonly byte[]? _key;
    private readonly Guid _viewer;
    private readonly Func<Guid, bool> _shown;

    public NameMask(byte[]? key, Guid viewer, Func<Guid, bool> shown)
    {
        _key = key;
        _viewer = viewer;
        _shown = shown;
    }

    public bool Active => _key is not null;

    /// <summary>True when <paramref name="userId"/> is another attendee whose name this reader does not get.</summary>
    public bool Hides(Guid userId) => _key is not null && userId != Guid.Empty && userId != _viewer && !_shown(userId);

    /// <summary>The id the reader sees for <paramref name="userId"/>: its stand-in when hidden, otherwise itself.</summary>
    public Guid Id(Guid userId) => Hides(userId) ? StandIn(_key!, userId) : userId;

    /// <summary>A version 8 UUID (RFC 9562) from HMAC-SHA-256 over the real id: stable within the meeting, unlinkable without the key.</summary>
    public static Guid StandIn(byte[] key, Guid userId)
    {
        Span<byte> hash = stackalloc byte[32];
        HMACSHA256.HashData(key, userId.ToByteArray(bigEndian: true), hash);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x80);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash[..16], bigEndian: true);
    }

    public MessageDto Apply(MessageDto message)
    {
        if (!Active)
        {
            return message;
        }

        var (html, text) = MaskMentions(message);
        return Masked(message) with { BodyHtml = html, BodyText = text };
    }

    /// <summary>A mention of a hidden attendee (by an organiser or presenter) names them only as "@Attendee", under their stand-in id.</summary>
    private (string Html, string Text) MaskMentions(MessageDto message)
    {
        var (html, text) = (message.BodyHtml, message.BodyText);
        foreach (var named in message.Mentions.Select(mention => mention.UserId).OfType<Guid>().Distinct().Where(Hides))
        {
            var label = "@" + JsonStringLocalizerFactory.Get("chat.hiddenAttendee", CultureInfo.CurrentUICulture);
            html = Regex.Replace(html, "(<span[^>]*data-id=\")" + Regex.Escape(named.ToString()) + "(\"[^>]*>)([^<]*)(</span>)", match =>
            {
                var shown = WebUtility.HtmlDecode(match.Groups[3].Value);
                if (shown.Length > 0)
                {
                    text = text.Replace(shown, label, StringComparison.Ordinal);
                }

                return match.Groups[1].Value + Id(named) + match.Groups[2].Value + WebUtility.HtmlEncode(label) + match.Groups[4].Value;
            }, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        }

        return (html, text);
    }

    private MessageDto Masked(MessageDto message) => message with
    {
        SenderId = Id(message.SenderId),
        ReplyTo = message.ReplyTo is { } quoted ? quoted with { SenderId = Id(quoted.SenderId) } : null,
        Reactions = [.. message.Reactions.Select(reaction => reaction with { UserIds = [.. reaction.UserIds.Select(Id)] })],
        Mentions = [.. message.Mentions.Select(mention => mention.UserId is { } named ? mention with { UserId = Id(named) } : mention)],
        Event = message.Event is { } happened ? happened with { ActorId = Id(happened.ActorId), UserIds = [.. happened.UserIds.Select(Id)] } : null,
    };

    public IReadOnlyList<MessageDto> Apply(IReadOnlyList<MessageDto> messages) => !Active ? messages : [.. messages.Select(Apply)];
}

public sealed class NameMasks(BlueChatDbContext db)
{
    /// <summary>The mask for <paramref name="viewer"/> reading <paramref name="conversationId"/>: none unless it is the chat of a meeting
    /// hiding attendee names and the viewer is one of its attendees.</summary>
    public async Task<NameMask> ForAsync(Guid conversationId, Guid viewer, CancellationToken ct)
    {
        var meeting = await db.Meetings.AsNoTracking().IgnoreQueryFilters()
            .FirstOrDefaultAsync(m => m.ConversationId == conversationId && m.NameMaskKey != null && m.DeletedAt == null, ct);
        if (meeting?.NameMaskKey is not { } key)
        {
            return NameMask.None;
        }

        var options = MeetingOptionsDto.Read(meeting.Options);
        bool shown(Guid userId) => MeetingRooms.RoleOf(meeting, options, userId) != CallRole.Attendee;
        return options.HideAttendeeNames && !shown(viewer) ? new NameMask(key, viewer, shown) : NameMask.None;
    }
}

/// <summary>The realtime side of <see cref="NameMasks"/> (T-508): an attendee's message notice names their stand-in to other attendees.</summary>
public sealed class MeetingSenderMask(BlueChatDbContext db) : ISenderMask
{
    public async Task<Func<Guid, Guid>?> ForAsync(Guid conversationId, Guid userId, CancellationToken ct)
    {
        var meeting = await db.Meetings.AsNoTracking().IgnoreQueryFilters()
            .FirstOrDefaultAsync(m => m.ConversationId == conversationId && m.NameMaskKey != null && m.DeletedAt == null, ct);
        if (meeting?.NameMaskKey is not { } key)
        {
            return null;
        }

        var options = MeetingOptionsDto.Read(meeting.Options);
        bool shown(Guid id) => MeetingRooms.RoleOf(meeting, options, id) != CallRole.Attendee;
        if (!options.HideAttendeeNames || shown(userId))
        {
            return null;
        }

        var standIn = NameMask.StandIn(key, userId);
        return recipient => recipient != userId && !shown(recipient) ? standIn : userId;
    }
}
