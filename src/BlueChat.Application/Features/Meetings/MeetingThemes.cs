using BlueChat.Application.Features.Chat;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Storage;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// Meeting themes (T-606; Microsoft Support "Use meeting themes in Microsoft Teams", read 2026-12-15): "an organization's logo, brand image,
/// and color theme" on "the pre-join and lobby screens, meeting controls, and more"; "If your IT admin enables meeting themes, they'll be
/// applied to meetings and events by default", and the organiser turns the "Meeting theme" toggle off or picks one under "Applied meeting
/// theme". Admins who edit policies make them. The count and image size are BlueChat's own rules.
/// </summary>
public static class MeetingThemeRules
{
    public const int MaxPerTenant = 5;
    public const int MaxImageBytes = 1024 * 1024;

    public static bool IsValidName(string? name) => name is not null && name.Trim().Length is > 0 and <= 64 && name.Trim() == name;
}

public enum MeetingThemeImage
{
    Logo,
    Image,
}

public sealed record MeetingThemeDto(Guid Id, string Name, string Color, bool Logo, bool Image)
{
    public static MeetingThemeDto Of(MeetingTheme theme) => new(theme.Id, theme.Name, theme.Color, theme.LogoKey is not null, theme.ImageKey is not null);
}

public sealed record GetMeetingThemes : IRequest<IReadOnlyList<MeetingThemeDto>>;

public sealed record CreateMeetingTheme(string Name, string Color) : IRequest<MeetingThemeDto>;

public sealed record DeleteMeetingTheme(Guid Id) : IRequest;

/// <summary>Sets a theme's logo or brand image; no bytes take it away.</summary>
public sealed record SetMeetingThemeImage(Guid Id, MeetingThemeImage Kind, byte[] Content) : IRequest<MeetingThemeDto>;

public sealed record GetMeetingThemeImage(Guid Id, MeetingThemeImage Kind) : IRequest<StoredObject>;

/// <summary>The theme a meeting's chat shows (its pre-join screen, lobby and call); null for a chat that is no meeting of mine or has none.</summary>
public sealed record GetAppliedMeetingTheme(Guid ConversationId) : IRequest<MeetingThemeDto?>;

public sealed class CreateMeetingThemeValidator : AbstractValidator<CreateMeetingTheme>
{
    public CreateMeetingThemeValidator()
    {
        RuleFor(r => r.Name).Must(MeetingThemeRules.IsValidName).WithErrorCode("meeting_theme_name_invalid");
        RuleFor(r => r.Color).Must(c => c is not null && EventThemes.Readable(c.ToLowerInvariant())).WithErrorCode("meeting_theme_color_invalid");
    }
}

public sealed class GetMeetingThemesHandler(BlueChatDbContext db) : IRequestHandler<GetMeetingThemes, IReadOnlyList<MeetingThemeDto>>
{
    public async Task<IReadOnlyList<MeetingThemeDto>> Handle(GetMeetingThemes request, CancellationToken ct) =>
        (await db.MeetingThemes.AsNoTracking().OrderBy(t => t.CreatedAt).ThenBy(t => t.Id).ToListAsync(ct)).Select(MeetingThemeDto.Of).ToList();
}

public sealed class CreateMeetingThemeHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<CreateMeetingTheme, MeetingThemeDto>
{
    public async Task<MeetingThemeDto> Handle(CreateMeetingTheme request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One tenant's additions run one at a time, so the limit and the unique name hold.
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.TenantId, "meeting-theme", ct);
        if (await db.MeetingThemes.CountAsync(ct) >= MeetingThemeRules.MaxPerTenant)
        {
            throw AppException.BadRequest("meeting_themes_full");
        }

        if (await db.MeetingThemes.AnyAsync(t => t.Name == request.Name, ct))
        {
            throw AppException.Conflict("meeting_theme_name_taken");
        }

        var theme = new MeetingTheme { Name = request.Name, Color = request.Color.ToLowerInvariant() };
        db.MeetingThemes.Add(theme);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return MeetingThemeDto.Of(theme);
    }
}

public sealed class DeleteMeetingThemeHandler(BlueChatDbContext db, TimeProvider clock) : IRequestHandler<DeleteMeetingTheme>
{
    public async Task Handle(DeleteMeetingTheme request, CancellationToken ct)
    {
        var theme = await db.MeetingThemes.FirstOrDefaultAsync(t => t.Id == request.Id, ct) ?? throw AppException.NotFound("meeting_theme_not_found");
        // Meetings that picked it fall back to the organisation's first theme.
        theme.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }
}

public sealed class SetMeetingThemeImageHandler(BlueChatDbContext db, ICurrentUser currentUser, IObjectStore objects, BcSettings settings)
    : IRequestHandler<SetMeetingThemeImage, MeetingThemeDto>
{
    public async Task<MeetingThemeDto> Handle(SetMeetingThemeImage request, CancellationToken ct)
    {
        var theme = await db.MeetingThemes.FirstOrDefaultAsync(t => t.Id == request.Id, ct) ?? throw AppException.NotFound("meeting_theme_not_found");
        string? key = null, type = null;
        if (request.Content.Length > 0)
        {
            if (request.Content.Length > MeetingThemeRules.MaxImageBytes)
            {
                throw AppException.BadRequest("meeting_theme_image_invalid");
            }

            type = CustomEmojiRules.SniffImage(request.Content) ?? throw AppException.BadRequest("meeting_theme_image_invalid");
            key = $"meeting-themes/{currentUser.TenantId:N}/{Guid.CreateVersion7():N}";
            await objects.PutAsync(settings.FilesBucket, key, request.Content, type, ct);
        }

        if (request.Kind == MeetingThemeImage.Logo)
        {
            (theme.LogoKey, theme.LogoType) = (key, type);
        }
        else
        {
            (theme.ImageKey, theme.ImageType) = (key, type);
        }

        await db.SaveChangesAsync(ct);
        return MeetingThemeDto.Of(theme);
    }
}

public sealed class GetMeetingThemeImageHandler(BlueChatDbContext db, IObjectStore objects, BcSettings settings) : IRequestHandler<GetMeetingThemeImage, StoredObject>
{
    public async Task<StoredObject> Handle(GetMeetingThemeImage request, CancellationToken ct)
    {
        var theme = await db.MeetingThemes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == request.Id, ct) ?? throw AppException.NotFound("meeting_theme_not_found");
        var (key, type) = request.Kind == MeetingThemeImage.Logo ? (theme.LogoKey, theme.LogoType) : (theme.ImageKey, theme.ImageType);
        if (key is null || type is null)
        {
            throw AppException.NotFound("meeting_theme_not_found");
        }

        var stored = await objects.GetAsync(settings.FilesBucket, key, ct) ?? throw AppException.NotFound("meeting_theme_not_found");
        return stored with { ContentType = type };
    }
}

public sealed class GetAppliedMeetingThemeHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetAppliedMeetingTheme, MeetingThemeDto?>
{
    public async Task<MeetingThemeDto?> Handle(GetAppliedMeetingTheme request, CancellationToken ct)
    {
        var meeting = await db.Meetings.AsNoTracking().FirstOrDefaultAsync(m => m.ConversationId == request.ConversationId, ct);
        var me = currentUser.UserId;
        // Only a meeting I may see: its organiser, an invitee or in its chat.
        if (meeting is null || (meeting.OrganizerId != me
            && !await db.MeetingInvitees.AnyAsync(i => i.MeetingId == meeting.Id && i.UserId == me, ct)
            && !await db.ConversationMembers.AnyAsync(m => m.ConversationId == meeting.ConversationId && m.UserId == me && m.LeftAt == null, ct)))
        {
            return null;
        }

        var options = MeetingOptionsDto.Read(meeting.Options);
        if (!options.Theme)
        {
            return null;
        }

        var themes = await db.MeetingThemes.AsNoTracking().OrderBy(t => t.CreatedAt).ThenBy(t => t.Id).ToListAsync(ct);
        var theme = themes.FirstOrDefault(t => t.Id == options.ThemeId) ?? themes.FirstOrDefault();
        return theme is null ? null : MeetingThemeDto.Of(theme);
    }
}
