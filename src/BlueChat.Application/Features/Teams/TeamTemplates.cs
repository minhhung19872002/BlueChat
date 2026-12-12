using System.Globalization;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Localization;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>A channel a template makes. Microsoft Learn: templates make standard channels only ("Team templates don't
/// support creating private channels"), at most 15 (learn.microsoft.com/en-us/microsoftteams/get-started-with-teams-templates-in-the-admin-console,
/// updated 2026-02-04, read 2026-11-30).</summary>
public sealed record TemplateChannel(string Name, string? Description);

/// <summary>A team template (T-051): what a new team starts with. Members, files, posts and the team image are never part
/// of it. <c>BuiltIn</c> templates come with BlueChat; the others are the tenant's own, kept by admins.</summary>
public sealed record TeamTemplateDto(Guid Id, string Name, string? Description, TeamVisibility Visibility, TeamSettings Settings,
    IReadOnlyList<TemplateChannel> Channels, bool BuiltIn);

public static class TeamTemplateLimits
{
    public const int MaxChannels = 15;
}

/// <summary>BlueChat's own templates; names come from the server resources in the caller's language.</summary>
public static class BuiltInTeamTemplates
{
    private static readonly (Guid Id, string Key, int Channels)[] All =
    [
        (Guid.Parse("0193f0a1-0000-7000-8000-000000000001"), "project", 3),
        (Guid.Parse("0193f0a1-0000-7000-8000-000000000002"), "event", 4),
        (Guid.Parse("0193f0a1-0000-7000-8000-000000000003"), "support", 3),
        (Guid.Parse("0193f0a1-0000-7000-8000-000000000004"), "onboarding", 4),
    ];

    public static IReadOnlyList<TeamTemplateDto> List(CultureInfo culture) => All.Select(item => Build(item, culture)).ToList();

    public static TeamTemplateDto? Find(Guid id, CultureInfo culture) =>
        All.Where(item => item.Id == id).Select(item => Build(item, culture)).FirstOrDefault();

    private static TeamTemplateDto Build((Guid Id, string Key, int Channels) item, CultureInfo culture)
    {
        string Text(string suffix) => JsonStringLocalizerFactory.Get($"template.{item.Key}.{suffix}", culture);
        return new TeamTemplateDto(item.Id, Text("name"), Text("description"), TeamVisibility.Private, new TeamSettings(),
            Enumerable.Range(1, item.Channels).Select(index => new TemplateChannel(Text($"channel{index}"), Text($"channel{index}.description"))).ToList(),
            BuiltIn: true);
    }
}

internal static class TeamTemplateStore
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static TeamTemplateDto ToDto(TeamTemplate template) => new(template.Id, template.Name, template.Description, template.Visibility,
        TeamSettings.Parse(template.Settings), JsonSerializer.Deserialize<List<TemplateChannel>>(template.Channels, Json) ?? [], BuiltIn: false);

    /// <summary>A template the caller may use: built in, or one of the tenant's.</summary>
    public static async Task<TeamTemplateDto> RequireAsync(BlueChatDbContext db, Guid id, CancellationToken ct) =>
        BuiltInTeamTemplates.Find(id, CultureInfo.CurrentUICulture)
        ?? (await db.TeamTemplates.AsNoTracking().FirstOrDefaultAsync(item => item.Id == id, ct) is { } own ? ToDto(own) : null)
        ?? throw AppException.NotFound("team_template_not_found");
}

/// <summary><c>All</c>: every template, hidden ones too, for those who keep templates or their policies; otherwise the ones the
/// caller's Teams policy does not hide.</summary>
public sealed record GetTeamTemplates(bool All = false) : IRequest<IReadOnlyList<TeamTemplateDto>>;

/// <summary>Admins: a new template of the tenant, or a change to one (<c>Id</c> set).</summary>
public sealed record SaveTeamTemplate(Guid? Id, string Name, string? Description, TeamVisibility Visibility, TeamSettings? Settings,
    IReadOnlyList<TemplateChannel> Channels) : IRequest<TeamTemplateDto>;

public sealed record DeleteTeamTemplate(Guid Id) : IRequest;

/// <summary>Admins: a template from an existing team — its visibility, settings and standard channels (Microsoft: "create a
/// template from an existing team").</summary>
public sealed record SaveTeamTemplateFromTeam(Guid TeamId, string Name, string? Description) : IRequest<TeamTemplateDto>;

internal static class TemplateValidation
{
    public static void Header<T>(AbstractValidator<T> validator, Func<T, string> name, Func<T, string?> description)
    {
        validator.RuleFor(request => name(request)).Must(value => !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= TeamLimits.MaxTeamName)
            .WithErrorCode("team_template_invalid");
        validator.RuleFor(request => description(request)).Must(value => value is null || value.Length <= TeamLimits.MaxDescription)
            .WithErrorCode("team_template_invalid");
    }
}

public sealed class SaveTeamTemplateValidator : AbstractValidator<SaveTeamTemplate>
{
    public SaveTeamTemplateValidator()
    {
        TemplateValidation.Header(this, request => request.Name, request => request.Description);
        // Org-wide teams take the whole directory (docs/00 Z1, B3); templates make private or public teams.
        RuleFor(request => request.Visibility).Must(visibility => visibility is TeamVisibility.Private or TeamVisibility.Public)
            .WithErrorCode("team_visibility_invalid");
        RuleFor(request => request.Channels).NotNull().Must(channels => channels.Count <= TeamTemplateLimits.MaxChannels)
            .WithErrorCode("team_template_channels_full");
        RuleForEach(request => request.Channels).Must(channel => ChannelNames.IsValid(channel.Name)
                && (channel.Description is null || channel.Description.Length <= TeamLimits.MaxDescription))
            .WithErrorCode("channel_name_invalid");
        RuleFor(request => request.Channels).Must(channels => channels.Select(channel => ChannelNames.Key(channel.Name)).Distinct().Count() == channels.Count)
            .WithErrorCode("channel_name_taken");
    }
}

public sealed class DeleteTeamTemplateValidator : AbstractValidator<DeleteTeamTemplate>
{
    public DeleteTeamTemplateValidator() => RuleFor(request => request.Id).NotEmpty();
}

public sealed class SaveTeamTemplateFromTeamValidator : AbstractValidator<SaveTeamTemplateFromTeam>
{
    public SaveTeamTemplateFromTeamValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        TemplateValidation.Header(this, request => request.Name, request => request.Description);
    }
}

public sealed class GetTeamTemplatesHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies)
    : IRequestHandler<GetTeamTemplates, IReadOnlyList<TeamTemplateDto>>
{
    public async Task<IReadOnlyList<TeamTemplateDto>> Handle(GetTeamTemplates request, CancellationToken ct)
    {
        if (request.All && !currentUser.Has(Permissions.TeamTemplatesEdit) && !currentUser.Has(Permissions.PoliciesView))
        {
            throw AppException.Forbidden("forbidden");
        }

        var hidden = request.All ? [] : (await policies.TeamsAsync(currentUser.UserId, ct)).HiddenTeamTemplates;
        return BuiltInTeamTemplates.List(CultureInfo.CurrentUICulture)
            .Concat((await db.TeamTemplates.AsNoTracking().OrderBy(item => item.Name).ThenBy(item => item.Id).ToListAsync(ct)).Select(TeamTemplateStore.ToDto))
            .Where(template => !hidden.Contains(template.Id))
            .ToList();
    }
}

public sealed class SaveTeamTemplateHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit) : IRequestHandler<SaveTeamTemplate, TeamTemplateDto>
{
    public async Task<TeamTemplateDto> Handle(SaveTeamTemplate request, CancellationToken ct)
    {
        var template = request.Id is { } id
            ? await db.TeamTemplates.FirstOrDefaultAsync(item => item.Id == id, ct) ?? throw AppException.NotFound("team_template_not_found")
            : db.TeamTemplates.Add(new TeamTemplate()).Entity;
        var old = request.Id is null ? null : JsonSerializer.Serialize(TeamTemplateStore.ToDto(template), TeamTemplateStore.Json);
        template.Name = request.Name.Trim();
        template.Description = CreateTeamHandler.Clean(request.Description);
        template.Visibility = request.Visibility;
        template.Settings = (request.Settings ?? new TeamSettings()).Serialize();
        template.Channels = JsonSerializer.Serialize(request.Channels.Select(channel => new TemplateChannel(channel.Name.Trim(), CreateTeamHandler.Clean(channel.Description))),
            TeamTemplateStore.Json);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        var dto = TeamTemplateStore.ToDto(template);
        await audit.WriteAsync(new AuditEntry(request.Id is null ? "team_template.create" : "team_template.update", AuditResult.Success, currentUser.TenantId,
            currentUser.UserId, Entity: "team_template", EntityId: template.Id.ToString(), OldValueJson: old,
            NewValueJson: JsonSerializer.Serialize(dto, TeamTemplateStore.Json)), ct);
        await transaction.CommitAsync(ct);
        return dto;
    }
}

public sealed class DeleteTeamTemplateHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit, TimeProvider clock) : IRequestHandler<DeleteTeamTemplate>
{
    public async Task Handle(DeleteTeamTemplate request, CancellationToken ct)
    {
        var template = await db.TeamTemplates.FirstOrDefaultAsync(item => item.Id == request.Id, ct) ?? throw AppException.NotFound("team_template_not_found");
        template.DeletedAt = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("team_template.delete", AuditResult.Success, currentUser.TenantId, currentUser.UserId,
            Entity: "team_template", EntityId: template.Id.ToString()), ct);
        await transaction.CommitAsync(ct);
    }
}

public sealed class SaveTeamTemplateFromTeamHandler(BlueChatDbContext db, IMediator mediator) : IRequestHandler<SaveTeamTemplateFromTeam, TeamTemplateDto>
{
    public async Task<TeamTemplateDto> Handle(SaveTeamTemplateFromTeam request, CancellationToken ct)
    {
        // Admins pick any team of the tenant, as in the admin centre; only its structure is copied.
        var team = await db.Teams.AsNoTracking().FirstOrDefaultAsync(item => item.Id == request.TeamId, ct) ?? throw AppException.NotFound("team_not_found");
        var channels = await db.Channels.AsNoTracking().Where(channel => channel.TeamId == team.Id && channel.Type == ChannelType.Standard && !channel.IsGeneral)
            .OrderBy(channel => channel.SortOrder).ThenBy(channel => channel.Id).Take(TeamTemplateLimits.MaxChannels)
            .Select(channel => new TemplateChannel(channel.Name, channel.Description)).ToListAsync(ct);
        return await mediator.Send(new SaveTeamTemplate(null, request.Name, request.Description,
            team.Visibility == TeamVisibility.Public ? TeamVisibility.Public : TeamVisibility.Private, TeamSettings.Parse(team.Settings), channels), ct);
    }
}
