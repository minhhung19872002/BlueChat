using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Storage;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// An event's theming (T-337; Microsoft Support "Customize a town hall in Microsoft Teams", read 2026-12-13: "Banner image", "Logo" and
/// "Theme color" to "customize event buttons, icons, and email links sent to attendees"; banner "at least 920x230px", logo "at least
/// 280x280px"). Webinars and town halls only. Images are files the organiser uploaded to the event's chat.
/// </summary>
public sealed record EventThemingDto(string? ThemeColor, bool Banner, bool Logo, Guid? BannerFileId = null, Guid? LogoFileId = null)
{
    /// <summary>The page's view (anyone with the code) leaves the file ids out; the organisers' view keeps them, to change one part only.</summary>
    public static EventThemingDto Of(Meeting meeting, bool withFiles = false) => new(meeting.ThemeColor, meeting.BannerFileId is not null, meeting.LogoFileId is not null,
        withFiles ? meeting.BannerFileId : null, withFiles ? meeting.LogoFileId : null);
}

public sealed record GetEventTheming(Guid MeetingId) : IRequest<EventThemingDto>;

public sealed class GetEventThemingHandler(MeetingAccess access) : IRequestHandler<GetEventTheming, EventThemingDto>
{
    public async Task<EventThemingDto> Handle(GetEventTheming request, CancellationToken ct) => EventThemingDto.Of(await access.RequireAsync(request.MeetingId, ct), withFiles: true);
}

public sealed record SetEventTheming(Guid MeetingId, Guid? BannerFileId, Guid? LogoFileId, string? ThemeColor) : IRequest<EventThemingDto>;

public enum EventImage
{
    Banner,
    Logo,
}

/// <summary>An event's banner or logo, for its page and its mails: anyone with the event's code (registrants outside the organisation too).</summary>
public sealed record GetEventImage(string Code, EventImage Image) : IRequest<StoredObject>;

public static class EventThemes
{
    public const long MaxImageBytes = 5L * 1024 * 1024;

    /// <summary>Buttons carry white text on the theme colour: it must reach 4.5:1 (WCAG 1.4.3), so "#rrggbb" dark enough.</summary>
    public static bool Readable(string colour)
    {
        if (colour.Length != 7 || colour[0] != '#' || !int.TryParse(colour.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out var rgb))
        {
            return false;
        }

        static double Channel(int value)
        {
            var s = value / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        var luminance = 0.2126 * Channel((rgb >> 16) & 255) + 0.7152 * Channel((rgb >> 8) & 255) + 0.0722 * Channel(rgb & 255);
        return 1.05 / (luminance + 0.05) >= 4.5;
    }

    public static bool IsEvent(Meeting meeting) => meeting.Type is MeetingType.Webinar or MeetingType.TownHall;
}

public sealed class SetEventThemingHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access) : IRequestHandler<SetEventTheming, EventThemingDto>
{
    public async Task<EventThemingDto> Handle(SetEventTheming request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        if (!Organizers.Includes(meeting, currentUser.UserId))
        {
            throw AppException.Forbidden("meeting_organizer_only");
        }

        if (!EventThemes.IsEvent(meeting))
        {
            throw AppException.BadRequest("event_theming_not_event");
        }

        var colour = string.IsNullOrWhiteSpace(request.ThemeColor) ? null : request.ThemeColor.Trim().ToLowerInvariant();
        if (colour is not null && !EventThemes.Readable(colour))
        {
            throw AppException.BadRequest("event_theme_color_invalid");
        }

        foreach (var fileId in new[] { request.BannerFileId, request.LogoFileId }.OfType<Guid>())
        {
            // The image the event already has stays allowed; a new one is an image of mine in the event's chat.
            if (fileId == meeting.BannerFileId || fileId == meeting.LogoFileId)
            {
                continue;
            }

            var ok = await db.Files.AnyAsync(file => file.Id == fileId && file.ConversationId == meeting.ConversationId && file.UploadedBy == currentUser.UserId
                && file.Status == FileStatus.Ready && file.Inline && file.ContentType.StartsWith("image/") && file.Size <= EventThemes.MaxImageBytes, ct);
            if (!ok)
            {
                throw AppException.BadRequest("event_image_invalid");
            }
        }

        meeting.BannerFileId = request.BannerFileId;
        meeting.LogoFileId = request.LogoFileId;
        meeting.ThemeColor = colour;
        await db.SaveChangesAsync(ct);
        return EventThemingDto.Of(meeting, withFiles: true);
    }
}

public sealed class GetEventImageHandler(BlueChatDbContext db, IObjectStore objects, BcSettings settings) : IRequestHandler<GetEventImage, StoredObject>
{
    public async Task<StoredObject> Handle(GetEventImage request, CancellationToken ct)
    {
        var meeting = await db.Meetings.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(m => m.JoinCode == request.Code && m.DeletedAt == null && (m.Type == MeetingType.Webinar || m.Type == MeetingType.TownHall), ct)
            ?? throw AppException.NotFound("event_image_not_found");
        var fileId = (request.Image == EventImage.Banner ? meeting.BannerFileId : meeting.LogoFileId) ?? throw AppException.NotFound("event_image_not_found");
        var file = await db.Files.IgnoreQueryFilters().Where(file => file.Id == fileId && file.TenantId == meeting.TenantId && file.DeletedAt == null)
            .Select(file => new { file.ObjectKey, file.ContentType }).SingleOrDefaultAsync(ct) ?? throw AppException.NotFound("event_image_not_found");
        // The type found in the bytes at upload (the store keeps the upload's generic type).
        var stored = await objects.GetAsync(settings.FilesBucket, file.ObjectKey, ct) ?? throw AppException.NotFound("event_image_not_found");
        return stored with { ContentType = file.ContentType };
    }
}
