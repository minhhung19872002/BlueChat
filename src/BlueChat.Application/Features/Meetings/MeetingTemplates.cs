using System.Text.Json;
using System.Text.Json.Nodes;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// Meeting templates (T-608; Microsoft Learn "Create a custom meeting template in Microsoft Teams", read 2026-12-15: templates "specify values
/// for many of the meeting options"; each option gets a value, and may be locked ("the meeting organizer can't change the option") or hidden
/// ("to prevent the meeting organizer from seeing an option"); "You can create up to 50 custom templates"). Templates are not edited after
/// they are made: an admin deletes one and makes another; meetings keep the options they got.
/// </summary>
public static class MeetingTemplateRules
{
    public const int MaxPerTenant = 50;

    /// <summary>The meeting options a template may set, by their JSON names.</summary>
    public static readonly IReadOnlySet<string> Keys = new HashSet<string>(StringComparer.Ordinal)
    {
        "lobbyBypass", "lobbyAdmitters", "presenters", "attendeeMic", "attendeeCamera", "chat", "reactions", "raiseHands", "qaOff", "recordAutomatically",
        "recorders", "preventCopying", "watermarkVideo", "watermarkSharedContent", "hideAttendeeNames", "attendanceReport", "labelId",
    };

    public static bool IsValidName(string? name) => name is not null && name.Trim().Length is > 0 and <= 64 && name.Trim() == name;

    /// <summary>The options with some keys' values from the template; null when the result is no valid options.</summary>
    public static MeetingOptionsDto? Merge(MeetingOptionsDto options, JsonObject values, IEnumerable<string> keys)
    {
        var merged = JsonSerializer.SerializeToNode(options, MeetingOptionsDto.Json)!.AsObject();
        foreach (var key in keys)
        {
            if (values.TryGetPropertyValue(key, out var value))
            {
                merged[key] = value?.DeepClone();
            }
        }

        try
        {
            return merged.Deserialize<MeetingOptionsDto>(MeetingOptionsDto.Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static JsonObject Values(MeetingTemplate template) => JsonNode.Parse(template.Values)?.AsObject() ?? [];

    /// <summary>The template's locked options over what the organiser sent.</summary>
    public static MeetingOptionsDto Lock(MeetingOptionsDto options, MeetingTemplate template) =>
        Merge(options, Values(template), template.Locked) ?? options;

    /// <summary>A new meeting's options with the template's values (and its label's settings), marked with the template.</summary>
    public static async Task<string> ApplyAsync(BlueChatDbContext db, Guid? templateId, string options, CancellationToken ct,
        IPolicyResolver? policies = null, Guid? me = null)
    {
        if (templateId is not { } id)
        {
            return options;
        }

        var template = await db.MeetingTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw AppException.BadRequest("meeting_template_not_found");
        // A template my meeting policy hides is not mine to schedule with (T-609).
        if (policies is not null && me is { } user && (await policies.MeetingAsync(user, ct)).HiddenMeetingTemplates.Contains(id))
        {
            throw AppException.Forbidden("meeting_template_hidden");
        }

        var values = Values(template);
        var merged = (Merge(MeetingOptionsDto.Read(options), values, values.Select(p => p.Key)) ?? MeetingOptionsDto.Read(options)) with { TemplateId = template.Id };
        if (merged.LabelId is { } labelId && await db.MeetingLabels.AsNoTracking().FirstOrDefaultAsync(l => l.Id == labelId, ct) is { } label)
        {
            merged = MeetingLabelRules.Apply(merged, MeetingLabelSettings.Read(label.Settings));
        }

        return JsonSerializer.Serialize(merged, MeetingOptionsDto.Json);
    }
}

public sealed record MeetingTemplateDto(Guid Id, string Name, string? Description, JsonObject Values, IReadOnlyList<string> Locked, IReadOnlyList<string> Hidden)
{
    public static MeetingTemplateDto Of(MeetingTemplate template) =>
        new(template.Id, template.Name, template.Description, MeetingTemplateRules.Values(template), template.Locked, template.Hidden);
}

/// <summary>The templates I may schedule with (those my meeting policy hides left out, T-609); <c>All</c> for admins managing them.</summary>
public sealed record GetMeetingTemplates(bool All = false) : IRequest<IReadOnlyList<MeetingTemplateDto>>;

public sealed record CreateMeetingTemplate(string Name, string? Description, JsonObject Values, IReadOnlyList<string> Locked, IReadOnlyList<string> Hidden)
    : IRequest<MeetingTemplateDto>;

public sealed record DeleteMeetingTemplate(Guid Id) : IRequest;

/// <summary>The template a meeting was scheduled with, for its options dialog (what it locks and hides); null when none or deleted.</summary>
public sealed record GetMeetingTemplateOf(Guid MeetingId) : IRequest<MeetingTemplateDto?>;

public sealed class GetMeetingTemplateOfHandler(BlueChatDbContext db, MeetingAccess access) : IRequestHandler<GetMeetingTemplateOf, MeetingTemplateDto?>
{
    public async Task<MeetingTemplateDto?> Handle(GetMeetingTemplateOf request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        return MeetingOptionsDto.Read(meeting.Options).TemplateId is { } id
            && await db.MeetingTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct) is { } template ? MeetingTemplateDto.Of(template) : null;
    }
}

public sealed class CreateMeetingTemplateValidator : AbstractValidator<CreateMeetingTemplate>
{
    public CreateMeetingTemplateValidator()
    {
        RuleFor(r => r.Name).Must(MeetingTemplateRules.IsValidName).WithErrorCode("meeting_template_name_invalid");
        RuleFor(r => r.Description).MaximumLength(256);
        // Values only for options a template may set; locked or hidden only options it sets.
        RuleFor(r => r).Must(r => r.Values is not null && r.Locked is not null && r.Hidden is not null
            && r.Values.All(p => MeetingTemplateRules.Keys.Contains(p.Key))
            && r.Locked.Concat(r.Hidden).All(k => r.Values.ContainsKey(k))
            && r.Locked.Distinct().Count() == r.Locked.Count && r.Hidden.Distinct().Count() == r.Hidden.Count)
            .WithErrorCode("meeting_template_values_invalid");
    }
}

public sealed class GetMeetingTemplatesHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies)
    : IRequestHandler<GetMeetingTemplates, IReadOnlyList<MeetingTemplateDto>>
{
    public async Task<IReadOnlyList<MeetingTemplateDto>> Handle(GetMeetingTemplates request, CancellationToken ct)
    {
        if (request.All && !currentUser.Has(Permissions.PoliciesView))
        {
            throw AppException.Forbidden("forbidden");
        }

        var hidden = request.All ? [] : (await policies.MeetingAsync(currentUser.UserId, ct)).HiddenMeetingTemplates;
        // Templates are read to show a meeting's locks too; only the list for scheduling leaves the hidden ones out.
        return (await db.MeetingTemplates.AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct))
            .Where(t => !hidden.Contains(t.Id)).Select(MeetingTemplateDto.Of).ToList();
    }
}

public sealed class CreateMeetingTemplateHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<CreateMeetingTemplate, MeetingTemplateDto>
{
    public async Task<MeetingTemplateDto> Handle(CreateMeetingTemplate request, CancellationToken ct)
    {
        // The values must make valid options (known enum names, the right types).
        if (MeetingTemplateRules.Merge(new MeetingOptionsDto(), request.Values, request.Values.Select(p => p.Key)) is not { } merged
            || (merged.Presenters == Presenters.Specific))
        {
            throw AppException.BadRequest("meeting_template_values_invalid");
        }

        if (merged.LabelId is { } labelId && !await db.MeetingLabels.AnyAsync(l => l.Id == labelId, ct))
        {
            throw AppException.BadRequest("meeting_label_not_found");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One tenant's additions run one at a time, so the limit and the unique name hold.
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.TenantId, "meeting-template", ct);
        if (await db.MeetingTemplates.CountAsync(ct) >= MeetingTemplateRules.MaxPerTenant)
        {
            throw AppException.BadRequest("meeting_templates_full");
        }

        if (await db.MeetingTemplates.AnyAsync(t => t.Name == request.Name, ct))
        {
            throw AppException.Conflict("meeting_template_name_taken");
        }

        var template = new MeetingTemplate
        {
            Name = request.Name, Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            Values = request.Values.ToJsonString(), Locked = [.. request.Locked], Hidden = [.. request.Hidden],
        };
        db.MeetingTemplates.Add(template);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return MeetingTemplateDto.Of(template);
    }
}

public sealed class DeleteMeetingTemplateHandler(BlueChatDbContext db, TimeProvider clock) : IRequestHandler<DeleteMeetingTemplate>
{
    public async Task Handle(DeleteMeetingTemplate request, CancellationToken ct)
    {
        var template = await db.MeetingTemplates.FirstOrDefaultAsync(t => t.Id == request.Id, ct) ?? throw AppException.NotFound("meeting_template_not_found");
        // Its meetings keep their options and are no longer locked by it.
        template.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }
}
