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

/// <summary>What a template keeps of a webinar.</summary>
public sealed record EventTemplateContent(string Title, string? DescriptionHtml, int Minutes, IReadOnlyList<Guid> PresenterIds, WebinarSettingsDto Settings);

public sealed record EventTemplatePresenterDto(Guid UserId, string DisplayName);

public sealed record EventTemplateDto(Guid Id, string Name, string? Description, string Title, string? DescriptionHtml, int Minutes,
    IReadOnlyList<EventTemplatePresenterDto> Presenters, WebinarSettingsDto Settings);

public sealed record GetMyEventTemplates : IRequest<IReadOnlyList<EventTemplateDto>>;

public sealed record SaveWebinarAsTemplate(Guid MeetingId, string Name, string? Description) : IRequest<EventTemplateDto>;

public sealed record DeleteEventTemplate(Guid Id) : IRequest;

public sealed class SaveWebinarAsTemplateValidator : AbstractValidator<SaveWebinarAsTemplate>
{
    public SaveWebinarAsTemplateValidator()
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
                c.PresenterIds.Where(names.ContainsKey).Select(id => new EventTemplatePresenterDto(id, names[id])).ToList(), c.Settings);
        }).ToList();
    }
}

public sealed class GetMyEventTemplatesHandler(BlueChatDbContext db, ICurrentUser user) : IRequestHandler<GetMyEventTemplates, IReadOnlyList<EventTemplateDto>>
{
    public async Task<IReadOnlyList<EventTemplateDto>> Handle(GetMyEventTemplates request, CancellationToken ct) =>
        await EventTemplateDtos.OfAsync(db, await db.EventTemplates.AsNoTracking().Where(t => t.OwnerId == user.UserId).OrderBy(t => t.Name).ToListAsync(ct), ct);
}

public sealed class SaveWebinarAsTemplateHandler(BlueChatDbContext db, MeetingAccess access, ICurrentUser user)
    : IRequestHandler<SaveWebinarAsTemplate, EventTemplateDto>
{
    public async Task<EventTemplateDto> Handle(SaveWebinarAsTemplate request, CancellationToken ct)
    {
        var meeting = await access.RequireOrganizerAsync(request.MeetingId, ct);
        var webinar = await db.Webinars.AsNoTracking().FirstOrDefaultAsync(w => w.MeetingId == request.MeetingId, ct) ?? throw AppException.NotFound("webinar_not_found");
        // "all your event settings except for the date and time": registration times, the recording and publishing are tied to the dates.
        var settings = WebinarRules.Dto(webinar) with { RegistrationStartsAt = null, RegistrationEndsAt = null, RecordingId = null, PublishedAt = null };
        var content = new EventTemplateContent(meeting.Title, meeting.DescriptionHtml, (int)Math.Round((meeting.EndAt - meeting.StartAt).TotalMinutes),
            MeetingOptionsDto.Read(meeting.Options).PresenterIds, settings);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, user.TenantId, user.UserId, "event-template", ct);
        if (await db.EventTemplates.CountAsync(t => t.OwnerId == user.UserId, ct) >= EventTemplateRules.MaxPerPerson)
        {
            throw AppException.BadRequest("event_templates_full");
        }

        var template = new EventTemplate
        {
            OwnerId = user.UserId, Name = request.Name.Trim(), Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            Content = JsonSerializer.Serialize(content, EventTemplateRules.Json),
        };
        db.EventTemplates.Add(template);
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
