using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Tenancy;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Calls;

/// <summary>
/// "Rate My Call" (T-803; Microsoft Learn "Use CQD to manage call and meeting quality in Microsoft Teams"): after some calls, people
/// are asked how the call went, "Thumbs Up" (5) or "Thumbs Down" (1), with optional verbatim feedback; 0 is a survey sent without a
/// rating. One answer per person and call; a later one replaces it.
/// </summary>
public sealed record RateCall(Guid CallId, int Rating, string? Comment) : IRequest;

public sealed class RateCallValidator : AbstractValidator<RateCall>
{
    public RateCallValidator()
    {
        RuleFor(r => r.Rating).Must(r => r is 0 or 1 or 5).WithErrorCode("call_rating_invalid");
        RuleFor(r => r.Comment).MaximumLength(CallRating.MaxComment).WithErrorCode("call_rating_invalid");
    }
}

public sealed class RateCallHandler(BlueChatDbContext db, ICurrentUser currentUser, ITenantContext tenant,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies) : IRequestHandler<RateCall>
{
    public async Task Handle(RateCall request, CancellationToken ct)
    {
        // Only someone who was in the call rates it.
        if (!await db.CallParticipants.AnyAsync(p => p.CallId == request.CallId && p.UserId == currentUser.UserId && p.JoinedAt != null, ct))
        {
            throw AppException.NotFound("call_not_found");
        }

        if (!await CallRatings.SurveysAsync(db, policies, currentUser.UserId, ct))
        {
            throw AppException.Forbidden("call_survey_off");
        }

        await CallRatings.StoreAsync(db, tenant.TenantId!.Value, request, currentUser.UserId, ct);
    }
}

/// <summary>The same from a guest without an account (T-804), by their pass: "When a meeting or event ends, anonymous participants see a
/// prompt on the screen that gives them the option to provide feedback" (Microsoft Learn "Manage feedback surveys for anonymous participants
/// in Teams meetings", updated 2026-07-09), unless the organisation sets FeedbackSurveyForAnonymousUsers to Disabled.</summary>
public sealed record GuestRateCall(string? Pass, RateCall Rating) : IRequest;

public sealed class GuestRateCallValidator : AbstractValidator<GuestRateCall>
{
    public GuestRateCallValidator() => RuleFor(r => r.Rating).SetValidator(new RateCallValidator());
}

public sealed class GuestRateCallHandler(BlueChatDbContext db, ITenantContext tenant, BlueChat.Infrastructure.Calls.GuestPasses passes) : IRequestHandler<GuestRateCall>
{
    public async Task Handle(GuestRateCall request, CancellationToken ct)
    {
        var pass = passes.Read(request.Pass) ?? throw AppException.NotFound("call_not_found");
        tenant.Set(pass.TenantId, null);
        var inCall = await (from p in db.CallParticipants
                            join c in db.Calls on p.CallId equals c.Id
                            join m in db.Meetings on c.ConversationId equals m.ConversationId
                            where p.CallId == request.Rating.CallId && p.UserId == pass.GuestId && p.GuestName != null && p.JoinedAt != null && m.Id == pass.MeetingId
                            select p.Id).AnyAsync(ct);
        if (!inCall)
        {
            throw AppException.NotFound("call_not_found");
        }

        if (await db.Tenants.AsNoTracking().Where(t => t.Id == pass.TenantId).Select(t => t.GuestSurveysOff).FirstOrDefaultAsync(ct))
        {
            throw AppException.Forbidden("call_survey_off");
        }

        await CallRatings.StoreAsync(db, pass.TenantId, request.Rating, pass.GuestId, ct);
    }
}

/// <summary>The organisation's meeting settings (T-804; Set-CsTeamsMeetingConfiguration): FeedbackSurveyForAnonymousUsers, "Enabled" by default;
/// and the "Email invitation" settings (T-819): LogoURL, LegalURL, HelpURL, CustomFooterText.</summary>
public sealed record MeetingSettingsDto(bool FeedbackSurveyForAnonymousUsers, string? LogoUrl = null, string? LegalUrl = null, string? HelpUrl = null,
    string? FooterText = null, bool ReportMeeting = true, bool SimultaneousSharing = true);

public sealed record GetMeetingSettings : IRequest<MeetingSettingsDto>;

/// <summary>Null invitation fields are cleared.</summary>
public sealed record SetMeetingSettings(bool FeedbackSurveyForAnonymousUsers, string? LogoUrl = null, string? LegalUrl = null, string? HelpUrl = null,
    string? FooterText = null, bool ReportMeeting = true, bool SimultaneousSharing = true) : IRequest<MeetingSettingsDto>;

public static class InviteSettings
{
    public const int MaxUrl = 2048;
    public const int MaxFooter = 1000;

    /// <summary>An address shown to everyone the invitation reaches: "Please ensure this URL is publicly accessible", so https only.</summary>
    public static bool ValidUrl(string? url) => string.IsNullOrWhiteSpace(url)
        || (url.Trim().Length <= MaxUrl && Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps);

    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static MeetingSettingsDto Dto(Tenant tenant) =>
        new(!tenant.GuestSurveysOff, tenant.InviteLogoUrl, tenant.InviteLegalUrl, tenant.InviteHelpUrl, tenant.InviteFooter, !tenant.MeetingReportsOff, !tenant.SimultaneousSharingOff);
}

public sealed class SetMeetingSettingsValidator : AbstractValidator<SetMeetingSettings>
{
    public SetMeetingSettingsValidator()
    {
        RuleFor(r => r.LogoUrl).Must(InviteSettings.ValidUrl).WithErrorCode("invite_url_invalid");
        RuleFor(r => r.LegalUrl).Must(InviteSettings.ValidUrl).WithErrorCode("invite_url_invalid");
        RuleFor(r => r.HelpUrl).Must(InviteSettings.ValidUrl).WithErrorCode("invite_url_invalid");
        RuleFor(r => r.FooterText).Must(text => text is null || text.Trim().Length <= InviteSettings.MaxFooter).WithErrorCode("invite_footer_too_long");
    }
}

public sealed class GetMeetingSettingsHandler(BlueChatDbContext db) : IRequestHandler<GetMeetingSettings, MeetingSettingsDto>
{
    public async Task<MeetingSettingsDto> Handle(GetMeetingSettings request, CancellationToken ct) =>
        InviteSettings.Dto(await db.Tenants.AsNoTracking().FirstAsync(ct));
}

public sealed class SetMeetingSettingsHandler(BlueChatDbContext db, ICurrentUser currentUser, BlueChat.Infrastructure.Audit.AuditWriter audit)
    : IRequestHandler<SetMeetingSettings, MeetingSettingsDto>
{
    public async Task<MeetingSettingsDto> Handle(SetMeetingSettings request, CancellationToken ct)
    {
        var tenant = await db.Tenants.IgnoreQueryFilters().SingleAsync(item => item.Id == currentUser.TenantId, ct);
        var before = InviteSettings.Dto(tenant);
        tenant.GuestSurveysOff = !request.FeedbackSurveyForAnonymousUsers;
        tenant.InviteLogoUrl = InviteSettings.Clean(request.LogoUrl);
        tenant.InviteLegalUrl = InviteSettings.Clean(request.LegalUrl);
        tenant.InviteHelpUrl = InviteSettings.Clean(request.HelpUrl);
        tenant.InviteFooter = InviteSettings.Clean(request.FooterText);
        tenant.MeetingReportsOff = !request.ReportMeeting;
        tenant.SimultaneousSharingOff = !request.SimultaneousSharing;
        var after = InviteSettings.Dto(tenant);
        if (after != before)
        {
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new BlueChat.Infrastructure.Audit.AuditEntry("meeting.settings", AuditResult.Success,
                currentUser.TenantId, currentUser.UserId, Entity: "tenant", EntityId: tenant.Id.ToString(),
                OldValueJson: System.Text.Json.JsonSerializer.Serialize(before),
                NewValueJson: System.Text.Json.JsonSerializer.Serialize(after)), ct);
        }

        return after;
    }
}

public static class CallRatings
{
    /// <summary>One call in ten asks (Microsoft Learn: Rate My Call "automatically pops up after one in every 10 calls, or 10 percent").</summary>
    public const int OneIn = 10;

    /// <summary>One answer per person (or guest) and call; a later one replaces it.</summary>
    public static async Task StoreAsync(BlueChatDbContext db, Guid tenantId, RateCall request, Guid userId, CancellationToken ct)
    {
        var comment = string.IsNullOrWhiteSpace(request.Comment) ? null : request.Comment.Trim();
        var existing = await db.CallRatings.FirstOrDefaultAsync(r => r.CallId == request.CallId && r.UserId == userId, ct);
        if (existing is null)
        {
            db.CallRatings.Add(new CallRating { TenantId = tenantId, CallId = request.CallId, UserId = userId, Rating = request.Rating, Comment = comment });
        }
        else
        {
            existing.Rating = request.Rating;
            existing.Comment = comment;
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Whether this person gets the survey: their calling policy's ReceiveSurveysMode, and with EnabledUserOverride their own choice.</summary>
    public static async Task<bool> SurveysAsync(BlueChatDbContext db, BlueChat.Infrastructure.Policies.IPolicyResolver policies, Guid userId, CancellationToken ct)
    {
        var mode = (await policies.CallingAsync(userId, ct)).ReceiveSurveysMode;
        if (mode == BlueChat.Infrastructure.Policies.SurveysMode.Disabled)
        {
            return false;
        }

        if (mode == BlueChat.Infrastructure.Policies.SurveysMode.Enabled)
        {
            return true;
        }

        var settings = await db.UserSettings.AsNoTracking().Where(s => s.UserId == userId).Select(s => s.Settings).FirstOrDefaultAsync(ct);
        return settings is null
            || System.Text.Json.JsonSerializer.Deserialize<BlueChat.Application.Features.Me.UserSettingsDto>(settings, BlueChat.Application.Features.Me.UserSettingsDto.Json)!.CallSurveys;
    }
}

/// <summary>The ratings of a period (T-803): how many, how many poor (1 or 2, as Microsoft's guide reads 1-2 as a bad call), and the latest
/// verbatim feedback with who gave it.</summary>
public sealed record CallRatingsDto(int Rated, int Poor, double PoorShare, IReadOnlyList<CallRatingCommentDto> Comments);

public sealed record CallRatingCommentDto(Guid CallId, Guid UserId, string DisplayName, int Rating, string Comment, DateTimeOffset At);
