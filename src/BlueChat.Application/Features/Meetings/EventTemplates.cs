using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// One's own event templates (T-862; Microsoft Support "Create an event in the Microsoft Teams Events app", read 2026-12-21: "Save an event as a
/// template to reuse for similar events in the future"; "Templates carry over all your event settings except for the date and time"; "More
/// options > Save as template", "Add a template name and description"; "The template will be available when you create a new event, under Your
/// saved templates. Edit, schedule, or delete templates from here."). For webinars: title, details, length, presenters and registration
/// settings; the date and time, registration start and end times, the recording and the published state stay behind. At most 50 per person.
/// </summary>
public static class EventTemplateRules
{
    public const int MaxPerPerson = 50;
    public const int MaxNameLength = 100;
    public const int MaxDescriptionLength = 500;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

/// <summary>What a template keeps of an event: a webinar's registration settings, or a town hall's audience, options and theme (T-920).</summary>
public sealed record EventTemplateContent(string Title, string? DescriptionHtml, int Minutes, IReadOnlyList<Guid> PresenterIds, WebinarSettingsDto? Settings,
    TownHallTemplate? TownHall = null);

/// <summary>A town hall's audience, meeting options (JSON) and theme.</summary>
public sealed record TownHallTemplate(bool Public, string Options, string? ThemeColor, Guid? BannerFileId, Guid? LogoFileId)
{
    public static TownHallTemplate Of(Meeting townHall) => new(MeetingOptionsDto.Read(townHall.Options).LobbyBypass == LobbyBypass.Everyone, townHall.Options,
        townHall.ThemeColor, townHall.BannerFileId, townHall.LogoFileId);
}

public sealed record EventTemplatePresenterDto(Guid UserId, string DisplayName);

public sealed record EventTemplateDto(Guid Id, string Name, string? Description, string Title, string? DescriptionHtml, int Minutes,
    IReadOnlyList<EventTemplatePresenterDto> Presenters, WebinarSettingsDto? Settings,
    // A town hall's template (T-920): who may watch; null for a webinar's.
    bool? TownHallPublic = null);

public sealed record GetMyEventTemplates : IRequest<IReadOnlyList<EventTemplateDto>>;

/// <summary>From a webinar or a town hall one organises; over one of one's own templates of the same kind with <c>ReplaceId</c> (T-974).</summary>
public sealed record SaveEventAsTemplate(Guid MeetingId, string Name, string? Description, Guid? ReplaceId = null) : IRequest<EventTemplateDto>;

public sealed record DeleteEventTemplate(Guid Id) : IRequest;

public sealed class SaveEventAsTemplateValidator : AbstractValidator<SaveEventAsTemplate>
{
    public SaveEventAsTemplateValidator()
    {
        RuleFor(request => request.Name).Must(name => !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= EventTemplateRules.MaxNameLength);
        RuleFor(request => request.Description).Must(text => text is null || text.Trim().Length <= EventTemplateRules.MaxDescriptionLength);
    }
}

internal static class EventTemplateDtos
{
    public static async Task<IReadOnlyList<EventTemplateDto>> OfAsync(BlueChatDbContext db, IReadOnlyList<EventTemplate> templates, CancellationToken ct)
    {
        var contents = templates.ToDictionary(t => t.Id, t => JsonSerializer.Deserialize<EventTemplateContent>(t.Content, EventTemplateRules.Json)!);
        var ids = contents.Values.SelectMany(c => c.PresenterIds).Distinct().ToList();
        // Presenters who left the organisation drop out.
        var names = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        return templates.Select(t =>
        {
            var c = contents[t.Id];
            return new EventTemplateDto(t.Id, t.Name, t.Description, c.Title, c.DescriptionHtml, c.Minutes,
                c.PresenterIds.Where(names.ContainsKey).Select(id => new EventTemplatePresenterDto(id, names[id])).ToList(), c.Settings, c.TownHall?.Public);
        }).ToList();
    }

    /// <summary>The template's co-organisers still in the organisation: they are invited to the new event, as they must be to organise it.</summary>
    public static async Task<List<Guid>> CoOrganizersAsync(BlueChatDbContext db, TownHallTemplate? template, CancellationToken ct)
    {
        var ids = template is null ? [] : MeetingOptionsDto.Read(template.Options).CoOrganizerIds;
        return ids.Count == 0 ? [] : await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id) && u.Status == UserStatus.Active).Select(u => u.Id).ToListAsync(ct);
    }

    /// <summary>Puts a town hall template's options and theme on a new town hall (T-920); its presenters and audience are the new event's own.</summary>
    public static async Task ApplyAsync(BlueChatDbContext db, IMediator mediator, TownHallTemplate template, Meeting meeting, CancellationToken ct)
    {
        var fresh = MeetingOptionsDto.Read(meeting.Options);
        var saved = MeetingOptionsDto.Read(template.Options);
        // Co-organisers who left and a label that was deleted drop out; interpreters are chosen among the people of one event.
        var invited = await db.MeetingInvitees.AsNoTracking().Where(i => i.MeetingId == meeting.Id && i.UserId != null).Select(i => i.UserId!.Value).ToListAsync(ct);
        var viewers = await db.Users.AsNoTracking().Where(u => saved.RecordingViewerIds.Contains(u.Id) && u.Status == UserStatus.Active).Select(u => u.Id).ToListAsync(ct);
        var labelled = saved.LabelId is { } labelId && await db.MeetingLabels.AnyAsync(l => l.Id == labelId, ct);
        await mediator.Send(new UpdateMeetingOptions(meeting.Id, TownHalls.ViewOnly(saved with
        {
            Locked = false, LobbyBypass = fresh.LobbyBypass, Discoverable = fresh.Discoverable, Presenters = fresh.Presenters, PresenterIds = fresh.PresenterIds,
            CoOrganizerIds = [.. saved.CoOrganizerIds.Where(invited.Contains)],
            ProducerIds = [.. saved.ProducerIds.Where(invited.Contains)], RecordingViewerIds = viewers,
            LabelId = labelled ? saved.LabelId : fresh.LabelId,
            Interpretation = false, Interpreters = [],
        })), ct);
        (meeting.ThemeColor, meeting.BannerFileId, meeting.LogoFileId) = (template.ThemeColor, template.BannerFileId, template.LogoFileId);
        await db.SaveChangesAsync(ct);
    }
}

public sealed class GetMyEventTemplatesHandler(BlueChatDbContext db, ICurrentUser user) : IRequestHandler<GetMyEventTemplates, IReadOnlyList<EventTemplateDto>>
{
    public async Task<IReadOnlyList<EventTemplateDto>> Handle(GetMyEventTemplates request, CancellationToken ct) =>
        await EventTemplateDtos.OfAsync(db, await db.EventTemplates.AsNoTracking().Where(t => t.OwnerId == user.UserId).OrderBy(t => t.Name).ToListAsync(ct), ct);
}

public sealed class SaveEventAsTemplateHandler(BlueChatDbContext db, MeetingAccess access, ICurrentUser user)
    : IRequestHandler<SaveEventAsTemplate, EventTemplateDto>
{
    public async Task<EventTemplateDto> Handle(SaveEventAsTemplate request, CancellationToken ct)
    {
        var meeting = await access.RequireOrganizerAsync(request.MeetingId, ct);
        var options = MeetingOptionsDto.Read(meeting.Options);
        var townHall = meeting.Type == MeetingType.TownHall ? TownHallTemplate.Of(meeting) : null;
        var webinar = townHall is not null ? null
            : await db.Webinars.AsNoTracking().FirstOrDefaultAsync(w => w.MeetingId == request.MeetingId, ct) ?? throw AppException.NotFound("webinar_not_found");
        // "all your event settings except for the date and time": registration times, the recording and publishing are tied to the dates.
        var settings = webinar is null ? null : WebinarRules.Dto(webinar) with { RegistrationStartsAt = null, RegistrationEndsAt = null, RecordingId = null, PublishedAt = null };
        var content = new EventTemplateContent(meeting.Title, meeting.DescriptionHtml, (int)Math.Round((meeting.EndAt - meeting.StartAt).TotalMinutes),
            options.PresenterIds, settings, townHall);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, user.TenantId, user.UserId, "event-template", ct);
        EventTemplate? replaced = null;
        if (request.ReplaceId is { } replaceId)
        {
            replaced = await db.EventTemplates.FirstOrDefaultAsync(t => t.Id == replaceId && t.OwnerId == user.UserId, ct)
                ?? throw AppException.NotFound("event_template_not_found");
            // A webinar's template stays a webinar's: the lists offer each kind where it can be used.
            if (JsonSerializer.Deserialize<EventTemplateContent>(replaced.Content, EventTemplateRules.Json)!.TownHall is null != townHall is null)
            {
                throw AppException.NotFound("event_template_not_found");
            }
        }

        if (replaced is null && await db.EventTemplates.CountAsync(t => t.OwnerId == user.UserId, ct) >= EventTemplateRules.MaxPerPerson)
        {
            throw AppException.BadRequest("event_templates_full");
        }

        var template = replaced ?? new EventTemplate { OwnerId = user.UserId, Name = "", Content = "" };
        template.Name = request.Name.Trim();
        template.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        template.Content = JsonSerializer.Serialize(content, EventTemplateRules.Json);
        if (replaced is null)
        {
            db.EventTemplates.Add(template);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (await EventTemplateDtos.OfAsync(db, [template], ct))[0];
    }
}

public sealed class DeleteEventTemplateHandler(BlueChatDbContext db, ICurrentUser user, TimeProvider clock) : IRequestHandler<DeleteEventTemplate>
{
    public async Task Handle(DeleteEventTemplate request, CancellationToken ct)
    {
        var template = await db.EventTemplates.FirstOrDefaultAsync(t => t.Id == request.Id && t.OwnerId == user.UserId, ct)
            ?? throw AppException.NotFound("event_template_not_found");
        template.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }
}
