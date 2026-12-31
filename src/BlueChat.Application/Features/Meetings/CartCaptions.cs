using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using BlueChat.Infrastructure.Tenancy;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// CART captions (T-793; Microsoft Support "Use CART captions in a Microsoft Teams meeting (human generated captions)", read 2026-12-20):
/// the organiser turns on "Provide CART captions", copies the link and sends it to the captioner, whose software posts each caption to it;
/// everyone in the meeting gets the caption at once (<c>call.cart</c>, and from the media node for guests, T-1038) and shows it when they turn captions on. Teams
/// "Obscenities are obscured by asterisks"; here the captioner's text goes out as typed, since a human writes it.
/// </summary>
public static class CartRules
{
    public const int MaxText = 1000;

    public const int MaxLanguage = 16;
}

/// <summary>The captioner's link of a meeting, for its organisers ("Copy link"); null while CART captions are off.</summary>
public sealed record GetCartLink(Guid MeetingId) : IRequest<string?>;

public sealed class GetCartLinkHandler(MeetingAccess access, ICurrentUser currentUser, BcSettings settings) : IRequestHandler<GetCartLink, string?>
{
    public async Task<string?> Handle(GetCartLink request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        if (!Organizers.Includes(meeting, currentUser.UserId))
        {
            throw AppException.Forbidden("meeting_organizer_only");
        }

        return meeting.CartToken is { } token ? $"{settings.WebUrl}/api/v1/cart/{token}" : null;
    }
}

/// <summary>A caption from the captioner's software: <paramref name="Sequence"/> counts up; <paramref name="Language"/> as it names it.</summary>
public sealed record PostCartCaption(string Token, string Text, long Sequence, string? Language) : IRequest;

public sealed class PostCartCaptionHandler(BlueChatDbContext db, ITenantContext tenant, IUserEventPublisher events, TimeProvider clock,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies, BlueChat.Infrastructure.Calls.MediaNodes nodes)
    : IRequestHandler<PostCartCaption>
{
    public async Task Handle(PostCartCaption request, CancellationToken ct)
    {
        // An unknown, turned-off or ended meeting's link reads the same: not found.
        var meeting = request.Token.Length is > 0 and <= 64
            ? await db.Meetings.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(m => m.CartToken == request.Token && m.DeletedAt == null, ct)
            : null;
        if (meeting is null || !MeetingOptionsDto.Read(meeting.Options).CartCaptions)
        {
            throw AppException.NotFound("not_found");
        }

        var text = request.Text.Trim();
        if (text.Length is 0 or > CartRules.MaxText || request.Language is { Length: > CartRules.MaxLanguage })
        {
            throw AppException.BadRequest("cart_caption_invalid");
        }

        tenant.Set(meeting.TenantId, null);
        // The organiser's meeting policy turned CART captions off since the link was made (T-797): the link stops working.
        if ((await policies.MeetingAsync(meeting.OrganizerId, ct)).AllowCartCaptionsScheduling == BlueChat.Infrastructure.Policies.CartCaptionsMode.Disabled)
        {
            throw AppException.NotFound("not_found");
        }

        var call = await db.Calls.AsNoTracking().FirstOrDefaultAsync(c => c.ConversationId == meeting.ConversationId && c.State != CallState.Ended, ct)
            ?? throw AppException.Conflict("call_ended");
        var people = await db.CallParticipants.AsNoTracking().Where(p => p.CallId == call.Id && p.Response == CallResponse.Joined)
            .Select(p => p.UserId).ToListAsync(ct);
        var at = clock.GetUtcNow();
        var payload = JsonSerializer.SerializeToElement(new { callId = call.Id, sequence = request.Sequence, language = request.Language, text, at },
            ValkeyUserEventPublisher.Json);
        await events.PublishManyAsync(people.Select(userId => new UserEvent(Guid.CreateVersion7(), call.TenantId, userId, "call.cart", payload, at)).ToList(), ct);
        // Guests and people of other organisations have no events here: they get it from the media node they are connected to (T-1038).
        await nodes.SendToCallAsync(call.NodeId, new BlueChat.Media.NodeCommand(call.Id, BlueChat.Media.NodeAction.Caption, Text: text, Sequence: request.Sequence));
    }
}
