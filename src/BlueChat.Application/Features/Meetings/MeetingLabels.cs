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
/// What a sensitivity label sets on a meeting (T-607; Microsoft Learn "Use sensitivity labels to protect calendar items, Teams meetings, and
/// chat", read 2026-12-15: "Who can bypass the lobby", "Who can present", "Who can record and transcribe", "Automatically record", "Video
/// watermark for screen sharing and camera streams", "Prevent copying and forwarding of meeting chat"). Null leaves the option to the
/// organiser. Sensitive-content detection is out of BlueChat's scope (spec §11). <c>EndToEndEncryption</c> (T-792; learn.microsoft.com "Manage
/// end-to-end encryption for Microsoft Teams meetings and one-to-one calls", updated 2026-10-06): "Sensitivity labels can enforce end-to-end
/// encryption even if the policy isn't enabled for the meeting organizer."
/// </summary>
public sealed record MeetingLabelSettings(LobbyBypass? LobbyBypass = null, Presenters? Presenters = null, MeetingRecorders? Recorders = null,
    bool? RecordAutomatically = null, bool? PreventCopying = null, bool? Watermark = null, bool? EndToEndEncryption = null)
{
    public static MeetingLabelSettings Read(string json) =>
        string.IsNullOrWhiteSpace(json) ? new() : JsonSerializer.Deserialize<MeetingLabelSettings>(json, MeetingOptionsDto.Json) ?? new();

    public string Write() => JsonSerializer.Serialize(this, MeetingOptionsDto.Json);
}

public static class MeetingLabelRules
{
    public const int MaxPerTenant = 10;

    public static bool IsValidName(string? name) => name is not null && name.Trim().Length is > 0 and <= 64 && name.Trim() == name;

    /// <summary>The label's settings over the options; a label cannot pick specific presenters (it names nobody).</summary>
    public static MeetingOptionsDto Apply(MeetingOptionsDto options, MeetingLabelSettings label) => options with
    {
        LobbyBypass = label.LobbyBypass ?? options.LobbyBypass,
        Presenters = label.Presenters ?? options.Presenters,
        Recorders = label.Recorders ?? options.Recorders,
        RecordAutomatically = label.RecordAutomatically ?? options.RecordAutomatically,
        PreventCopying = label.PreventCopying ?? options.PreventCopying,
        AllowForwarding = label.PreventCopying == true ? false : options.AllowForwarding,
        WatermarkVideo = label.Watermark ?? options.WatermarkVideo,
        WatermarkSharedContent = label.Watermark ?? options.WatermarkSharedContent,
        EndToEndEncryption = label.EndToEndEncryption ?? options.EndToEndEncryption,
    };

    /// <summary>The meeting's label turns end-to-end encryption on, whatever the organiser's policy (T-792).</summary>
    public static async Task<bool> EnforcesEndToEndAsync(BlueChatDbContext db, MeetingOptionsDto options, CancellationToken ct) =>
        options.LabelId is { } labelId && await db.MeetingLabels.AsNoTracking().Where(l => l.Id == labelId).Select(l => l.Settings).FirstOrDefaultAsync(ct) is { } settings
        && MeetingLabelSettings.Read(settings).EndToEndEncryption == true;

    /// <summary>"Apply a default label to meetings and calendar events": a new meeting's options with the default label, when there is one.</summary>
    public static async Task<string> WithDefaultAsync(BlueChatDbContext db, string options, CancellationToken ct)
    {
        var label = await db.MeetingLabels.AsNoTracking().FirstOrDefaultAsync(l => l.IsDefault, ct);
        return label is null ? options
            : JsonSerializer.Serialize(Apply(MeetingOptionsDto.Read(options), MeetingLabelSettings.Read(label.Settings)) with { LabelId = label.Id }, MeetingOptionsDto.Json);
    }

    /// <summary>A new meeting's options with the label chosen when scheduling (unless its template locks the label), and a required one there.</summary>
    public static async Task<string> ChooseAsync(BlueChatDbContext db, string options, Guid? chosen, bool required, CancellationToken ct)
    {
        var current = MeetingOptionsDto.Read(options);
        var locked = current.TemplateId is { } templateId
            && await db.MeetingTemplates.AsNoTracking().AnyAsync(t => t.Id == templateId && t.Locked.Contains("labelId"), ct);
        if (chosen is { } labelId && !locked)
        {
            var label = await db.MeetingLabels.AsNoTracking().FirstOrDefaultAsync(l => l.Id == labelId, ct) ?? throw AppException.BadRequest("meeting_label_not_found");
            current = Apply(current, MeetingLabelSettings.Read(label.Settings)) with { LabelId = label.Id };
        }

        if (required && current.LabelId is null && await db.MeetingLabels.AnyAsync(ct))
        {
            throw AppException.BadRequest("meeting_label_required");
        }

        return JsonSerializer.Serialize(current, MeetingOptionsDto.Json);
    }

    /// <summary>The meeting of a chat, when I organise it, am invited to it or am in its chat; null otherwise.</summary>
    public static async Task<Meeting?> MeetingOfChatAsync(BlueChatDbContext db, Guid me, Guid conversationId, CancellationToken ct)
    {
        var meeting = await db.Meetings.AsNoTracking().FirstOrDefaultAsync(m => m.ConversationId == conversationId, ct);
        if (meeting is null || meeting.OrganizerId == me
            || await db.MeetingInvitees.AnyAsync(i => i.MeetingId == meeting.Id && i.UserId == me, ct)
            || await db.ConversationMembers.AnyAsync(m => m.ConversationId == meeting.ConversationId && m.UserId == me && m.LeftAt == null, ct))
        {
            return meeting;
        }

        return null;
    }
}

public sealed record MeetingLabelDto(Guid Id, string Name, string? Description, bool Default, MeetingLabelSettings Settings)
{
    public static MeetingLabelDto Of(MeetingLabel label) => new(label.Id, label.Name, label.Description, label.IsDefault, MeetingLabelSettings.Read(label.Settings));
}

public sealed record GetMeetingLabels : IRequest<IReadOnlyList<MeetingLabelDto>>;

public sealed record CreateMeetingLabel(string Name, string? Description, bool Default, MeetingLabelSettings Settings) : IRequest<MeetingLabelDto>;

public sealed record DeleteMeetingLabel(Guid Id) : IRequest;

/// <summary>The label a meeting's chat carries, for people of the organisation in it ("Participants from your organization see the label").</summary>
public sealed record GetAppliedMeetingLabel(Guid ConversationId) : IRequest<MeetingLabelDto?>;

public sealed class CreateMeetingLabelValidator : AbstractValidator<CreateMeetingLabel>
{
    public CreateMeetingLabelValidator()
    {
        RuleFor(r => r.Name).Must(MeetingLabelRules.IsValidName).WithErrorCode("meeting_label_name_invalid");
        RuleFor(r => r.Description).MaximumLength(256);
        RuleFor(r => r.Settings).NotNull().Must(s => s is null || ((s.LobbyBypass is null || Enum.IsDefined(s.LobbyBypass.Value))
            && (s.Presenters is null || (Enum.IsDefined(s.Presenters.Value) && s.Presenters != Presenters.Specific))
            && (s.Recorders is null || Enum.IsDefined(s.Recorders.Value)))).WithErrorCode("meeting_label_settings_invalid");
    }
}

public sealed class GetMeetingLabelsHandler(BlueChatDbContext db) : IRequestHandler<GetMeetingLabels, IReadOnlyList<MeetingLabelDto>>
{
    public async Task<IReadOnlyList<MeetingLabelDto>> Handle(GetMeetingLabels request, CancellationToken ct) =>
        (await db.MeetingLabels.AsNoTracking().OrderBy(l => l.CreatedAt).ThenBy(l => l.Id).ToListAsync(ct)).Select(MeetingLabelDto.Of).ToList();
}

public sealed class CreateMeetingLabelHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<CreateMeetingLabel, MeetingLabelDto>
{
    public async Task<MeetingLabelDto> Handle(CreateMeetingLabel request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One tenant's additions run one at a time, so the limit, the unique name and the one default hold.
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.TenantId, "meeting-label", ct);
        if (await db.MeetingLabels.CountAsync(ct) >= MeetingLabelRules.MaxPerTenant)
        {
            throw AppException.BadRequest("meeting_labels_full");
        }

        if (await db.MeetingLabels.AnyAsync(l => l.Name == request.Name, ct))
        {
            throw AppException.Conflict("meeting_label_name_taken");
        }

        if (request.Default)
        {
            await db.MeetingLabels.Where(l => l.IsDefault).ExecuteUpdateAsync(s => s.SetProperty(l => l.IsDefault, false), ct);
        }

        var label = new MeetingLabel
        {
            Name = request.Name, Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(), IsDefault = request.Default,
            Settings = request.Settings.Write(),
        };
        db.MeetingLabels.Add(label);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return MeetingLabelDto.Of(label);
    }
}

public sealed class DeleteMeetingLabelHandler(BlueChatDbContext db, TimeProvider clock) : IRequestHandler<DeleteMeetingLabel>
{
    public async Task Handle(DeleteMeetingLabel request, CancellationToken ct)
    {
        var label = await db.MeetingLabels.FirstOrDefaultAsync(l => l.Id == request.Id, ct) ?? throw AppException.NotFound("meeting_label_not_found");
        // Meetings that carry it keep the options it set; they show no label any more and the organiser may change them again.
        label.DeletedAt = clock.GetUtcNow();
        label.IsDefault = false;
        await db.SaveChangesAsync(ct);
    }
}

public sealed class GetAppliedMeetingLabelHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetAppliedMeetingLabel, MeetingLabelDto?>
{
    public async Task<MeetingLabelDto?> Handle(GetAppliedMeetingLabel request, CancellationToken ct)
    {
        var meeting = await MeetingLabelRules.MeetingOfChatAsync(db, currentUser.UserId, request.ConversationId, ct);
        if (meeting is null || MeetingOptionsDto.Read(meeting.Options).LabelId is not { } labelId)
        {
            return null;
        }

        var label = await db.MeetingLabels.AsNoTracking().FirstOrDefaultAsync(l => l.Id == labelId, ct);
        return label is null ? null : MeetingLabelDto.Of(label);
    }
}
