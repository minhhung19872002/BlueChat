using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Meetings;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using BlueChat.Infrastructure.Tenancy;
using FluentValidation;
using Microsoft.AspNetCore.DataProtection;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>A question of a webinar's registration form (T-648; Microsoft Learn "Manage the registration form for Teams events", updated
/// 2026-11-07, read 2026-12-15): a standard one (<paramref name="Preset"/>, "Organizers can't edit these preset questions") or a custom one in
/// one of the formats "Text input, Choices, Checkbox (Yes/No)" (<paramref name="Kind"/>: text when absent, "choice", "yesNo").
/// <paramref name="Terms"/>: the organiser's text of the "Legal terms" standard question (T-661), which registrants read and accept.</summary>
public sealed record WebinarQuestion(string Id, string Label, bool Required, string? Kind = null, IReadOnlyList<string>? Choices = null, string? Preset = null,
    string? Terms = null);

public sealed record WebinarSettingsDto(bool Public, int? Capacity, bool RequireApproval, bool Waitlist, IReadOnlyList<WebinarQuestion> Questions, bool RegistrationOpen,
    DateTimeOffset? RegistrationEndsAt = null, DateTimeOffset? RegistrationStartsAt = null, int? ReminderHours = null, Guid? RecordingId = null,
    bool? AttendeeMails = null, DateTimeOffset? PublishedAt = null,
    // "Allow sharing to social media from event site" (T-867); null keeps it.
    bool? SocialSharing = null);

/// <summary>A presenter on the event site (T-865, T-868): their bio as the organiser wrote it.</summary>
public sealed record WebinarPagePresenter(Guid Id, string Name, string? Title, string? Bio, bool Photo);

/// <summary>What anyone with the link sees of a webinar (its registration page).</summary>
public sealed record WebinarPageDto(string Code, string Title, string? DescriptionHtml, DateTimeOffset StartAt, DateTimeOffset EndAt, string TimeZone,
    string OrganizerName, bool Public, bool RegistrationOpen, int? SeatsLeft, IReadOnlyList<WebinarQuestion> Questions, bool Cancelled,
    EventThemingDto? Theming = null, DateTimeOffset? RegistrationOpensAt = null, bool Recording = false, bool Draft = false,
    // The presenters shown on the event site (T-865): the first six not hidden, in the organiser's order.
    IReadOnlyList<WebinarPagePresenter>? Presenters = null,
    // Share buttons on the event site after registering (T-867): public webinars whose organiser allows it.
    bool SocialSharing = false);

/// <summary>A registration; <paramref name="AttendedSeconds"/>: time in the webinar's calls all told (T-188), null if they never came.</summary>
public sealed record WebinarRegistrationDto(Guid Id, string Name, string Email, RegistrationStatus Status, DateTimeOffset RegisteredAt,
    IReadOnlyDictionary<string, string> Answers, int? AttendedSeconds = null);

/// <summary>A webinar (T-185, docs/00 D60): a meeting people register for; presenters present, attendees watch (no mic or camera by default).</summary>
public sealed record CreateWebinar(string Title, string? DescriptionHtml, DateTimeOffset StartAt, DateTimeOffset EndAt, string TimeZone,
    IReadOnlyList<Guid> PresenterIds, WebinarSettingsDto Settings, bool Publish = true) : IRequest<MeetingDto>;

/// <summary>
/// "Publish site" (T-860; Microsoft Support "Publicize a webinar in Microsoft Teams", read 2026-12-21: "Select View draft to see how the event
/// page will look to potential attendees, then select Publish site and confirm"; publishing makes it "discoverable by potential attendees").
/// Until then the event page and registration are the organiser's draft; it cannot be taken back (Microsoft describes no unpublishing).
/// </summary>
public sealed record PublishWebinar(Guid MeetingId) : IRequest<WebinarSettingsDto>;

/// <summary>
/// "Duplicate" (T-861; Microsoft Support "Create an event in the Microsoft Teams Events app", read 2026-12-21: "When you duplicate an event, the
/// event details, added people and groups, and settings will be copied over to a new one"): a new draft webinar with the same title, details,
/// time, presenters and registration settings; registrations and a published recording stay with the original.
/// </summary>
public sealed record DuplicateWebinar(Guid MeetingId) : IRequest<MeetingDto>;

public sealed record UpdateWebinarSettings(Guid MeetingId, WebinarSettingsDto Settings) : IRequest<WebinarSettingsDto>;

public sealed record GetWebinarSettings(Guid MeetingId) : IRequest<WebinarSettingsDto>;

/// <summary>The registration page; anyone with the code (public webinars), people of the organisation (private ones).</summary>
/// <summary><paramref name="View"/>: the page is being opened (counted for the organiser's insights, T-870), not refreshed.</summary>
public sealed record GetWebinarPage(string Code, bool View = false) : IRequest<WebinarPageDto>;

/// <summary>Registers; in a private webinar the signed-in person registers themselves (name and address from the directory).</summary>
public sealed record RegisterForWebinar(string Code, string? Name, string? Email, IReadOnlyDictionary<string, string>? Answers, string? ClientAddress = null)
    : IRequest<RegistrationStatus>;

/// <summary>Cancels one's own registration with the secret from the join link.</summary>
public sealed record CancelWebinarRegistration(string Code, string Token) : IRequest;

public sealed record GetWebinarRegistrations(Guid MeetingId) : IRequest<IReadOnlyList<WebinarRegistrationDto>>;

/// <summary>The organiser approves or rejects a pending registration, or cancels any.</summary>
public sealed record AnswerWebinarRegistration(Guid MeetingId, Guid RegistrationId, RegistrationStatus Status) : IRequest<WebinarRegistrationDto>;

/// <summary>The registration report as CSV (T-188).</summary>
public sealed record ExportWebinarRegistrations(Guid MeetingId) : IRequest<string>;

public static class WebinarRules
{
    public const int MaxQuestions = 10;

    public const int MaxChoices = 10;

    /// <summary>The standard questions (T-648) with the label kept for them: "Address, City, State, Zip or postal code, Country/region,
    /// Industry, Job title, Organization".</summary>
    public static readonly IReadOnlyDictionary<string, string> Presets = new Dictionary<string, string>
    {
        ["address"] = "Address", ["city"] = "City", ["state"] = "State", ["postalCode"] = "Zip or postal code", ["country"] = "Country/region",
        ["industry"] = "Industry", ["jobTitle"] = "Job title", ["organization"] = "Organization",
        // T-661 (Microsoft Support "Manage webinar registration in Microsoft Teams", read 2026-12-15): "You can also include legal terms for
        // potential attendees to view and accept"; Learn lists "Legal terms" among the standard questions.
        [LegalTerms] = "Legal terms",
    };

    public const string LegalTerms = "legalTerms";

    public const int MaxTerms = 4000;

    public const string ChoiceKind = "choice";
    public const string YesNoKind = "yesNo";

    /// <summary>The answers a yes/no question takes.</summary>
    public static readonly string[] YesNo = ["yes", "no"];

    /// <summary>Whether a question is well formed: a known standard one as it stands, or a custom one of a known format.</summary>
    public static bool WellFormed(WebinarQuestion q) => q.Preset is null
        ? q.Kind switch
        {
            null or "text" or YesNoKind => q.Choices is null || q.Choices.Count == 0,
            ChoiceKind => q.Choices is { Count: >= 2 and <= MaxChoices } c && c.All(x => x is { Length: > 0 } && x.Trim().Length is > 0 and <= 100)
                && c.Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() == c.Count,
            _ => false,
        }
        : Presets.ContainsKey(q.Preset) && q.Kind is null or "text" && (q.Choices is null || q.Choices.Count == 0)
            && (q.Preset == LegalTerms ? q.Terms?.Trim().Length is > 0 and <= MaxTerms : q.Terms is null);

    /// <summary>Whether an answer fits its question: one of the choices, yes/no, or the legal terms accepted.</summary>
    public static bool Fits(WebinarQuestion q, string answer) => q.Preset == LegalTerms ? answer.Trim() == "yes" : q.Kind switch
    {
        ChoiceKind => q.Choices!.Contains(answer.Trim()),
        YesNoKind => YesNo.Contains(answer.Trim()),
        _ => true,
    };
    /// <summary>The address kept for someone of the organisation who has none (never mailed).</summary>
    public const string NoMailDomain = "@no-mail.invalid";

    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static IReadOnlyList<WebinarQuestion> Questions(string json) => JsonSerializer.Deserialize<List<WebinarQuestion>>(json, Json) ?? [];

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static WebinarSettingsDto Dto(Webinar w) => new(w.Public, w.Capacity, w.RequireApproval, w.Waitlist, Questions(w.Questions), w.RegistrationOpen,
        w.RegistrationEndsAt, w.RegistrationStartsAt, w.ReminderHours, w.RecordingId, w.AttendeeMails, w.PublishedAt, w.SocialSharing);

    /// <summary>Whether people may register now (T-649; Microsoft Support "Manage webinar registration in Microsoft Teams", read 2026-12-15:
    /// "By default, registration is open until the event ends unless the organizer enables and sets a different registration end time").
    /// T-650: "Limit when potential attendees can register for the webinar by setting registration start and end times."</summary>
    public static bool Open(Webinar webinar, Meeting meeting, DateTimeOffset now) =>
        webinar.RegistrationOpen && meeting.CancelledAt is null && now < meeting.EndAt && (webinar.RegistrationEndsAt is not { } end || now < end)
        && (webinar.RegistrationStartsAt is not { } start || now >= start);

    /// <summary>Registration has a start time still to come (T-650): the page says when it opens.</summary>
    public static DateTimeOffset? OpensLater(Webinar webinar, DateTimeOffset now) => webinar.RegistrationStartsAt is { } start && now < start ? start : null;

    /// <summary>A registration end time must come before the webinar ends.</summary>
    public static void CheckEnd(WebinarSettingsDto settings, DateTimeOffset endAt)
    {
        if (settings.RegistrationEndsAt is { } end && end >= endAt)
        {
            throw AppException.BadRequest("webinar_registration_end_invalid");
        }

        if (settings.RegistrationStartsAt is { } start && (start >= endAt || (settings.RegistrationEndsAt is { } close && start >= close)))
        {
            throw AppException.BadRequest("webinar_registration_end_invalid");
        }
    }

    /// <summary>The organiser's events policy: webinars at all, and public ones only when everyone may join.</summary>
    public static void Allow(EventsPolicySettings policy, WebinarSettingsDto settings)
    {
        if (!policy.AllowWebinars)
        {
            throw AppException.Forbidden("webinars_disabled");
        }

        if (settings.Public && policy.EventAccessType != EventAccess.Everyone)
        {
            throw AppException.Forbidden("webinar_public_disabled");
        }

        // AllowedQuestionTypesInRegistrationForm (T-648): "Required only", "Standard and required only", or all of them.
        var allowed = policy.AllowedQuestionTypesInRegistrationForm;
        if ((allowed == RegistrationQuestions.DefaultOnly && settings.Questions.Count > 0)
            || (allowed == RegistrationQuestions.DefaultAndPredefinedOnly && settings.Questions.Any(q => q.Preset is null)))
        {
            throw AppException.Forbidden("webinar_question_type_disabled");
        }
    }

    /// <summary>Open to people without an account now: set public, and the organiser's policy still lets everyone in.</summary>
    public static bool OpenToEveryone(Webinar webinar, EventsPolicySettings policy) =>
        webinar.Public && policy.AllowWebinars && policy.EventAccessType == EventAccess.Everyone;

    public static void Apply(Webinar w, WebinarSettingsDto s)
    {
        w.Public = s.Public;
        w.Capacity = s.Capacity;
        w.RequireApproval = s.RequireApproval;
        w.Waitlist = s.Waitlist && s.Capacity is not null;
        w.Questions = JsonSerializer.Serialize(s.Questions.Select(q => q.Preset is null
            ? q with { Label = q.Label.Trim(), Kind = q.Kind is "text" ? null : q.Kind, Choices = q.Kind == ChoiceKind ? q.Choices!.Select(c => c.Trim()).ToList() : null }
            : q with { Label = Presets[q.Preset], Kind = null, Choices = null, Terms = q.Preset == LegalTerms ? q.Terms!.Trim() : null }), Json);
        w.RegistrationOpen = s.RegistrationOpen;
        w.RegistrationEndsAt = s.RegistrationEndsAt?.ToUniversalTime();
        w.RegistrationStartsAt = s.RegistrationStartsAt?.ToUniversalTime();
        w.ReminderHours = s.ReminderHours == WebinarReminders.DefaultReminderHours ? null : s.ReminderHours;
        w.SocialSharing = s.SocialSharing ?? w.SocialSharing;
    }
}

public sealed class WebinarSettingsValidator : AbstractValidator<WebinarSettingsDto>
{
    public WebinarSettingsValidator()
    {
        RuleFor(s => s.Capacity).InclusiveBetween(1, 1000).When(s => s.Capacity is not null).WithErrorCode("webinar_settings_invalid");
        // "Webinar email reminders must be sent a minimum of one hour before the event starts" (T-653); a week at most.
        RuleFor(s => s.ReminderHours).InclusiveBetween(1, WebinarReminders.MaxReminderHours).When(s => s.ReminderHours is not null)
            .WithErrorCode("webinar_settings_invalid");
        RuleFor(s => s.Questions).NotNull().Must(q => q.Count <= WebinarRules.MaxQuestions && q.All(x => x.Id is { Length: > 0 and <= 40 }
            && (x.Preset is not null || x.Label is { Length: > 0 and <= 200 }) && WebinarRules.WellFormed(x)) && q.Select(x => x.Id).Distinct().Count() == q.Count
            && q.Where(x => x.Preset is not null).Select(x => x.Preset).Distinct().Count() == q.Count(x => x.Preset is not null)).WithErrorCode("webinar_settings_invalid");
    }
}

public sealed class CreateWebinarValidator : AbstractValidator<CreateWebinar>
{
    public CreateWebinarValidator()
    {
        RuleFor(r => r.Settings).NotNull().SetValidator(new WebinarSettingsValidator());
        RuleFor(r => r.PresenterIds).NotNull().Must(p => p.Count <= 50).WithErrorCode("webinar_settings_invalid");
    }
}

public sealed class UpdateWebinarSettingsValidator : AbstractValidator<UpdateWebinarSettings>
{
    public UpdateWebinarSettingsValidator() => RuleFor(r => r.Settings).NotNull().SetValidator(new WebinarSettingsValidator());
}

public sealed class CreateWebinarHandler(BlueChatDbContext db, IMediator mediator, MeetingAccess access, IPolicyResolver policies, ICurrentUser user,
    TimeProvider clock)
    : IRequestHandler<CreateWebinar, MeetingDto>
{
    public async Task<MeetingDto> Handle(CreateWebinar request, CancellationToken ct)
    {
        // The events policy (docs/00 D63): may this person hold webinars, and open to everyone?
        WebinarRules.Allow(await policies.EventsAsync(user.UserId, ct), request.Settings);
        WebinarRules.CheckEnd(request.Settings, request.EndAt);
        // Presenters are invited (their chat, their calendar); attendees come by registering.
        var created = await mediator.Send(new CreateMeeting(request.Title, request.DescriptionHtml, request.StartAt, request.EndAt, request.TimeZone, null,
            request.PresenterIds.Distinct().Select(id => new MeetingInviteeInput(id, null)).ToList()), ct);
        var meeting = await db.Meetings.FirstAsync(m => m.Id == created.Meeting.Id, ct);
        meeting.Type = MeetingType.Webinar;
        // Attendees "have limited audio and video permissions": no mic, no camera, presenters chosen by name.
        meeting.Options = JsonSerializer.Serialize(new MeetingOptionsDto
        {
            Presenters = Presenters.Specific, PresenterIds = request.PresenterIds.Distinct().ToList(), AttendeeMic = false, AttendeeCamera = false,
            // Attendance and engagement reports as the events policy sets them (T-646).
            AttendanceReport = (await MeetingOptionsDto.ReportRuleAsync(policies, meeting, ct)).Default,
        }, MeetingOptionsDto.Json);
        // Published at once unless saved as a draft to publish later (T-860).
        var webinar = new Webinar { MeetingId = meeting.Id, PublishedAt = request.Publish ? clock.GetUtcNow() : null };
        WebinarRules.Apply(webinar, request.Settings);
        db.Webinars.Add(webinar);
        await db.SaveChangesAsync(ct);
        return await access.DtoAsync(meeting, ct);
    }
}

public sealed class PublishWebinarHandler(BlueChatDbContext db, MeetingAccess access, WebinarRegistrations registrations, TimeProvider clock) : IRequestHandler<PublishWebinar, WebinarSettingsDto>
{
    public async Task<WebinarSettingsDto> Handle(PublishWebinar request, CancellationToken ct)
    {
        var meeting = await access.RequireOrganizerAsync(request.MeetingId, ct);
        var webinar = await db.Webinars.FirstOrDefaultAsync(w => w.MeetingId == request.MeetingId, ct) ?? throw AppException.NotFound("webinar_not_found");
        if (meeting.CancelledAt is not null)
        {
            throw AppException.BadRequest("meeting_cancelled");
        }

        if (webinar.PublishedAt is null)
        {
            webinar.PublishedAt = clock.GetUtcNow();
            foreach (var presenter in await db.WebinarRegistrations.Where(r => r.MeetingId == meeting.Id && r.Presenter).ToListAsync(ct))
            {
                if (await registrations.UntoldAsync(presenter, ct))
                {
                    registrations.InvitePresenter(meeting, presenter);
                }
            }
        }

        await db.SaveChangesAsync(ct);
        return WebinarRules.Dto(webinar);
    }
}

public sealed class DuplicateWebinarHandler(BlueChatDbContext db, MeetingAccess access, WebinarRegistrations registrations, IMediator mediator) : IRequestHandler<DuplicateWebinar, MeetingDto>
{
    public async Task<MeetingDto> Handle(DuplicateWebinar request, CancellationToken ct)
    {
        var meeting = await access.RequireOrganizerAsync(request.MeetingId, ct);
        var webinar = await db.Webinars.AsNoTracking().FirstOrDefaultAsync(w => w.MeetingId == request.MeetingId, ct) ?? throw AppException.NotFound("webinar_not_found");
        var settings = WebinarRules.Dto(webinar) with { RecordingId = null, PublishedAt = null };
        var options = MeetingOptionsDto.Read(meeting.Options);
        var copy = await mediator.Send(new CreateWebinar(meeting.Title, meeting.DescriptionHtml, meeting.StartAt, meeting.EndAt, meeting.TimeZone,
            options.PresenterIds, settings, Publish: false), ct);

        // "the event details, added people and groups, and settings will be copied over" (Events app; Microsoft Support "Schedule a webinar in
        // Microsoft Teams", read 2026-12-21: co-organizers, event theme, customized emails, meeting options): the people invited by the
        // organiser (not those a registration made invitees), then the meeting options, the theme and the worded mails.
        var registrants = await db.WebinarRegistrations.Where(r => r.MeetingId == meeting.Id && r.UserId != null).Select(r => r.UserId!.Value).ToListAsync(ct);
        var invitees = await db.MeetingInvitees.AsNoTracking().Where(i => i.MeetingId == meeting.Id && (i.UserId == null || !registrants.Contains(i.UserId.Value)))
            .Select(i => new MeetingInviteeInput(i.UserId, i.Email, i.Required)).ToListAsync(ct);
        if (invitees.Count > 0)
        {
            await mediator.Send(new UpdateMeeting(copy.Id, meeting.Title, meeting.DescriptionHtml, meeting.StartAt, meeting.EndAt, meeting.TimeZone,
                meeting.Recurrence, invitees), ct);
        }

        await mediator.Send(new UpdateMeetingOptions(copy.Id, options with { Locked = false }), ct);
        var target = await db.Meetings.FirstAsync(m => m.Id == copy.Id, ct);
        (target.ThemeColor, target.BannerFileId, target.LogoFileId) = (meeting.ThemeColor, meeting.BannerFileId, meeting.LogoFileId);
        var targetWebinar = await db.Webinars.FirstAsync(w => w.MeetingId == copy.Id, ct);
        (targetWebinar.MailTemplates, targetWebinar.AttendeeMails) = (webinar.MailTemplates, webinar.AttendeeMails);

        // The external presenters (T-1017), each with their own link to the copy. The copy still has the old date, so they hear of it once it is
        // published. The event site's order, hidden presenters and bios go by the presenters' ids, new for the external ones.
        var ids = new Dictionary<Guid, Guid>();
        foreach (var external in await db.WebinarRegistrations.AsNoTracking().Where(r => r.MeetingId == meeting.Id && r.Presenter).OrderBy(r => r.CreatedAt).ToListAsync(ct))
        {
            var presenter = new WebinarRegistration
            {
                MeetingId = copy.Id, Name = external.Name, Email = external.Email, Presenter = true, Status = RegistrationStatus.Registered, TokenHash = [],
            };
            registrations.NewLink(presenter);
            db.WebinarRegistrations.Add(presenter);
            ids[external.Id] = presenter.Id;
        }

        var layout = SitePresenterList.Layout(webinar);
        targetWebinar.SitePresenters = JsonSerializer.Serialize(new SitePresentersLayout(layout.Order?.Select(Copied).ToList(), layout.Hidden?.Select(Copied).ToList(),
            layout.Bios?.ToDictionary(bio => Copied(bio.Key), bio => bio.Value)), WebinarRules.Json);
        Guid Copied(Guid id) => ids.GetValueOrDefault(id, id);
        await db.SaveChangesAsync(ct);
        return await access.DtoAsync(target, ct);
    }
}

public sealed class GetWebinarSettingsHandler(BlueChatDbContext db, MeetingAccess access) : IRequestHandler<GetWebinarSettings, WebinarSettingsDto>
{
    public async Task<WebinarSettingsDto> Handle(GetWebinarSettings request, CancellationToken ct)
    {
        await access.RequireOrganizerAsync(request.MeetingId, ct);
        return WebinarRules.Dto(await db.Webinars.AsNoTracking().FirstOrDefaultAsync(w => w.MeetingId == request.MeetingId, ct)
            ?? throw AppException.NotFound("webinar_not_found"));
    }
}

public sealed class UpdateWebinarSettingsHandler(BlueChatDbContext db, MeetingAccess access, IPolicyResolver policies) : IRequestHandler<UpdateWebinarSettings, WebinarSettingsDto>
{
    public async Task<WebinarSettingsDto> Handle(UpdateWebinarSettings request, CancellationToken ct)
    {
        var meeting = await access.RequireOrganizerAsync(request.MeetingId, ct);
        WebinarRules.Allow(await policies.EventsAsync(meeting.OrganizerId, ct), request.Settings);
        WebinarRules.CheckEnd(request.Settings, meeting.EndAt);
        var webinar = await db.Webinars.FirstOrDefaultAsync(w => w.MeetingId == request.MeetingId, ct) ?? throw AppException.NotFound("webinar_not_found");
        // "Enable attendee emails" (T-659; Microsoft Support "Manage webinar emails in Microsoft Teams", read 2026-12-15): "You can only change
        // this setting before the event site is published"; here, before anyone registered. People without an account get their join link
        // only by mail, so a public webinar keeps its mails.
        var mails = request.Settings.AttendeeMails ?? webinar.AttendeeMails;
        if (mails != webinar.AttendeeMails && await db.WebinarRegistrations.AnyAsync(r => r.MeetingId == webinar.MeetingId, ct))
        {
            throw AppException.Conflict("webinar_attendee_mails_locked");
        }

        if (!mails && request.Settings.Public)
        {
            throw AppException.BadRequest("webinar_attendee_mails_public");
        }

        WebinarRules.Apply(webinar, request.Settings);
        webinar.AttendeeMails = mails;
        await db.SaveChangesAsync(ct);
        return WebinarRules.Dto(webinar);
    }
}

/// <summary>Finds a webinar by its meeting's join code across organisations (codes are unique) and sets the tenant.</summary>
public sealed class WebinarLookup(BlueChatDbContext db, ITenantContext tenant)
{
    public async Task<(Meeting Meeting, Webinar Webinar)> FindAsync(string code, CancellationToken ct)
    {
        var digits = MeetingCodes.Normalize(code);
        var meeting = digits.Length == 12
            ? await db.Meetings.IgnoreQueryFilters().FirstOrDefaultAsync(m => m.JoinCode == digits && m.DeletedAt == null && m.Type == MeetingType.Webinar, ct)
            : null;
        if (meeting is null)
        {
            throw AppException.NotFound("webinar_not_found");
        }

        // Someone signed in to another organisation: their session's organisation cannot change in this request (BUG-079).
        if (tenant.TenantId is { } signedIn && signedIn != meeting.TenantId)
        {
            throw AppException.Forbidden("webinar_other_organization");
        }

        tenant.Set(meeting.TenantId, tenant.UserId);
        var webinar = await db.Webinars.FirstAsync(w => w.MeetingId == meeting.Id, ct);
        return (meeting, webinar);
    }

    public Task<int> TakenAsync(Guid meetingId, CancellationToken ct) =>
        db.WebinarRegistrations.CountAsync(r => r.MeetingId == meetingId && r.Status == RegistrationStatus.Registered && !r.Presenter, ct);
}

public sealed class GetWebinarPageHandler(BlueChatDbContext db, WebinarLookup lookup, ICurrentUser user, IPolicyResolver policies, TimeProvider clock)
    : IRequestHandler<GetWebinarPage, WebinarPageDto>
{
    public async Task<WebinarPageDto> Handle(GetWebinarPage request, CancellationToken ct)
    {
        var (meeting, webinar) = await lookup.FindAsync(request.Code, ct);
        // A draft (T-860) is "View draft" for those running it (organiser, co-organisers and presenters, as in Microsoft's "organizers and
        // co-organizers can access" drafts); for everyone else it is not there yet.
        var draft = webinar.PublishedAt is null;
        if (draft && !(user.IsResolved && user.TenantId == meeting.TenantId && OpenEventChatHandler.Staff(meeting).Contains(user.UserId)))
        {
            throw AppException.NotFound("webinar_not_found");
        }

        // A private webinar shows itself to people of its organisation only (so does a public one the organiser's policy closed).
        if (!WebinarRules.OpenToEveryone(webinar, await policies.EventsAsync(meeting.OrganizerId, ct)) && !(user.IsResolved && user.TenantId == meeting.TenantId))
        {
            throw AppException.NotFound("webinar_not_found");
        }

        // A view of the published site by someone not running it (T-870).
        if (request.View && !draft && !(user.IsResolved && user.TenantId == meeting.TenantId && OpenEventChatHandler.Staff(meeting).Contains(user.UserId)))
        {
            await db.Webinars.IgnoreQueryFilters().Where(w => w.Id == webinar.Id).ExecuteUpdateAsync(u => u.SetProperty(w => w.PageViews, w => w.PageViews + 1), ct);
        }

        var organizer = await db.Users.Where(u => u.Id == meeting.OrganizerId).Select(u => u.DisplayName).FirstOrDefaultAsync(ct) ?? "";
        var left = webinar.Capacity is { } cap ? Math.Max(0, cap - await lookup.TakenAsync(meeting.Id, ct)) : (int?)null;
        return new WebinarPageDto(meeting.JoinCode, meeting.Title, meeting.DescriptionHtml, meeting.StartAt, meeting.EndAt, meeting.TimeZone, organizer,
            webinar.Public, WebinarRules.Open(webinar, meeting, clock.GetUtcNow()), left, WebinarRules.Questions(webinar.Questions), meeting.CancelledAt is not null,
            EventThemingDto.Of(meeting), WebinarRules.OpensLater(webinar, clock.GetUtcNow()), webinar.RecordingId is not null, draft,
            (await SitePresenterList.OfAsync(db, meeting, webinar, ct)).Where(p => !p.Hidden).Take(SitePresenterList.Shown)
                .Select(p => new WebinarPagePresenter(p.Id, p.Name, p.Title, p.Bio, p.Photo)).ToList(),
            webinar.Public && webinar.SocialSharing);
    }
}

/// <summary>Registration, confirmation mail and the waitlist (T-185, T-186).</summary>
public sealed class WebinarRegistrations(BlueChatDbContext db, BcSettings settings, Microsoft.AspNetCore.DataProtection.IDataProtectionProvider protection,
    TimeProvider clock)
{
    private readonly Microsoft.AspNetCore.DataProtection.IDataProtector _tokens = protection.CreateProtector("BlueChat.WebinarTokens.v1");

    /// <summary>A webinar's link opens its page; a town hall has none, so its external presenters' link leads straight in (T-864).</summary>
    public string LinkOf(Meeting meeting, string token) =>
        $"{settings.WebUrl}/{(meeting.Type == MeetingType.TownHall ? "presenter" : "webinar")}/{meeting.JoinCode}?t={token}";

    /// <summary>The registrant's join link again (reminders), or null for an older registration without a sealed secret.</summary>
    public string? LinkOf(Meeting meeting, WebinarRegistration registration) =>
        registration.SealedToken is { } sealedToken ? LinkOf(meeting, _tokens.Unprotect(sealedToken)) : null;

    /// <summary>
    /// Tells a registrant their seat is gone (cancelled or rejected): the invitation is withdrawn, and someone of the
    /// organisation loses what the registration gave them — the invitation and the way into the call (BUG-079).
    /// </summary>
    public async Task WithdrawAsync(Meeting meeting, WebinarRegistration registration, CancellationToken ct)
    {
        if (registration.UserId is { } userId)
        {
            var now = clock.GetUtcNow();
            await db.MeetingInvitees.Where(i => i.MeetingId == meeting.Id && i.UserId == userId).ExecuteUpdateAsync(u => u.SetProperty(i => i.DeletedAt, now), ct);
            await db.ConversationMembers.Where(m => m.ConversationId == meeting.ConversationId && m.UserId == userId && m.LeftAt == null
                && m.Role == ConversationMemberRole.Audience).ExecuteUpdateAsync(u => u.SetProperty(m => m.LeftAt, now), ct);
            var call = await db.Calls.Where(c => c.ConversationId == meeting.ConversationId && c.State != CallState.Ended).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
            if (call is { } callId)
            {
                // Tracked, so the meeting's call events tell that they left the lobby (docs/00 D90); saved with the withdrawal.
                foreach (var participant in await db.CallParticipants.Where(p => p.CallId == callId && p.UserId == userId).ToListAsync(ct))
                {
                    participant.Response = CallResponse.Denied;
                }
            }
        }

        await WithdrawMailAsync(meeting, registration, ct);
    }

    /// <summary>Tells a registrant where their registration stands (T-652; Microsoft Support "Manage webinar emails in Microsoft Teams", read
    /// 2026-12-15): "Attendee pending approval", "Attendee waitlisting", "Attendee rejection", each sent "Immediately". No calendar entry: they
    /// have no seat.</summary>
    public void Notify(Meeting meeting, WebinarRegistration registration, string method)
    {
        if (!registration.Email.EndsWith(WebinarRules.NoMailDomain, StringComparison.Ordinal))
        {
            db.MeetingMails.Add(new MeetingMail
            {
                MeetingId = meeting.Id, Email = registration.Email, Name = registration.Name, Method = method, Sequence = meeting.IcsSequence,
                NextAttemptAt = clock.GetUtcNow(),
            });
        }
    }

    private async Task WithdrawMailAsync(Meeting meeting, WebinarRegistration registration, CancellationToken ct)
    {
        if (!await UntoldAsync(registration, ct) && !registration.Email.EndsWith(WebinarRules.NoMailDomain, StringComparison.Ordinal))
        {
            db.MeetingMails.Add(new MeetingMail
            {
                MeetingId = meeting.Id, Email = registration.Email, Name = registration.Name, Method = "CANCEL", Sequence = meeting.IcsSequence + 1,
                NextAttemptAt = clock.GetUtcNow(), JoinUrl = LinkOf(meeting, registration),
            });
        }
    }

    /// <summary>Accepts a registration: a fresh join link, the confirmation (an invitation with that link), a seat taken.</summary>
    public async Task ConfirmAsync(Meeting meeting, WebinarRegistration registration, CancellationToken ct)
    {
        var token = NewLink(registration);
        registration.Status = RegistrationStatus.Registered;
        // People of the organisation join like any invitee (their chat and calendar); others through their link.
        if (registration.UserId is { } userId && !await db.MeetingInvitees.AnyAsync(i => i.MeetingId == meeting.Id && i.UserId == userId, ct))
        {
            db.MeetingInvitees.Add(new MeetingInvitee { MeetingId = meeting.Id, UserId = userId, Required = false });
            if (!await db.ConversationMembers.AnyAsync(m => m.ConversationId == meeting.ConversationId && m.UserId == userId && m.LeftAt == null, ct))
            {
                db.ConversationMembers.Add(new ConversationMember
                {
                    ConversationId = meeting.ConversationId, UserId = userId, Role = ConversationMemberRole.Audience, JoinedAt = clock.GetUtcNow(),
                    HistoryToSequence = 0, // the audience reaches the call, not the organisers' chat (BUG-079)
                });
            }
        }

        if (!registration.Email.EndsWith(WebinarRules.NoMailDomain, StringComparison.Ordinal))
        {
            db.MeetingMails.Add(new MeetingMail
            {
                MeetingId = meeting.Id, Email = registration.Email, Name = registration.Name, Method = "REQUEST", Sequence = meeting.IcsSequence,
                NextAttemptAt = clock.GetUtcNow(), JoinUrl = LinkOf(meeting, token),
            });
        }
    }

    /// <summary>A fresh join link for the registration; the old one stops working.</summary>
    public string NewLink(WebinarRegistration registration)
    {
        var token = WebinarRules.NewToken();
        registration.TokenHash = WebinarRules.Hash(token);
        registration.SealedToken = _tokens.Protect(token);
        return token;
    }

    /// <summary>An external presenter copied with a webinar (T-1017), who has heard nothing of the copy yet: publishing it invites them.</summary>
    public async Task<bool> UntoldAsync(WebinarRegistration presenter, CancellationToken ct) =>
        presenter.Presenter && !await db.MeetingMails.AnyAsync(m => m.MeetingId == presenter.MeetingId && m.Email == presenter.Email, ct);

    /// <summary>An external presenter's invitation with their own link (T-864).</summary>
    public void InvitePresenter(Meeting meeting, WebinarRegistration presenter)
    {
        if (!presenter.Email.EndsWith(WebinarRules.NoMailDomain, StringComparison.Ordinal))
        {
            db.MeetingMails.Add(new MeetingMail
            {
                MeetingId = meeting.Id, Email = presenter.Email, Name = presenter.Name, Method = "REQUEST", Sequence = meeting.IcsSequence,
                NextAttemptAt = clock.GetUtcNow(), JoinUrl = LinkOf(meeting, presenter),
            });
        }
    }

    /// <summary>Takes an external presenter off (T-864): the invitation is withdrawn and the link stops working.</summary>
    public async Task RemovePresenterAsync(Meeting meeting, WebinarRegistration presenter, CancellationToken ct)
    {
        presenter.Status = RegistrationStatus.Cancelled;
        presenter.DeletedAt = clock.GetUtcNow();
        await WithdrawMailAsync(meeting, presenter, ct);
    }

    /// <summary>A seat came free: the first on the waitlist takes it.</summary>
    public async Task PromoteAsync(Meeting meeting, Webinar webinar, CancellationToken ct)
    {
        if (!webinar.Waitlist || webinar.Capacity is not { } cap || await db.WebinarRegistrations.CountAsync(r => r.MeetingId == meeting.Id
                && r.Status == RegistrationStatus.Registered && !r.Presenter, ct) >= cap)
        {
            return;
        }

        if (await db.WebinarRegistrations.Where(r => r.MeetingId == meeting.Id && r.Status == RegistrationStatus.Waitlisted).OrderBy(r => r.CreatedAt)
                .FirstOrDefaultAsync(ct) is { } next)
        {
            await ConfirmAsync(meeting, next, ct);
        }
    }
}

public sealed class RegisterForWebinarValidator : AbstractValidator<RegisterForWebinar>
{
    public RegisterForWebinarValidator()
    {
        RuleFor(r => r.Name).MaximumLength(100);
        RuleFor(r => r.Email).MaximumLength(320);
        RuleFor(r => r.Answers).Must(a => a is null || (a.Count <= WebinarRules.MaxQuestions && a.Values.All(v => v.Length <= 1000))).WithErrorCode("webinar_answers_invalid");
    }
}

public sealed class RegisterForWebinarHandler(BlueChatDbContext db, WebinarLookup lookup, WebinarRegistrations registrations, ICurrentUser user,
    IPolicyResolver policies, PublicFormLimit limit, TimeProvider clock) : IRequestHandler<RegisterForWebinar, RegistrationStatus>
{
    public async Task<RegistrationStatus> Handle(RegisterForWebinar request, CancellationToken ct)
    {
        var (meeting, webinar) = await lookup.FindAsync(request.Code, ct);
        // Nobody registers for a draft (T-860), its organiser neither: "View draft" only shows the page.
        if (webinar.PublishedAt is null)
        {
            throw AppException.BadRequest("webinar_not_published");
        }

        string name, email;
        Guid? userId = null;
        if (user.IsResolved && user.TenantId == meeting.TenantId)
        {
            // Someone of the organisation registers as themselves; without an address they are kept by id (and get no mail:
            // the webinar is in their calendar as an invitee).
            (name, email, userId) = (user.DisplayName, user.Email ?? $"{user.UserId:N}{WebinarRules.NoMailDomain}", user.UserId);
        }
        else if (WebinarRules.OpenToEveryone(webinar, await policies.EventsAsync(meeting.OrganizerId, ct)))
        {
            name = (request.Name ?? "").Trim();
            email = (request.Email ?? "").Trim();
            if (name.Length == 0 || !System.Net.Mail.MailAddress.TryCreate(email, out var parsed) || parsed.Address != email)
            {
                throw AppException.BadRequest("webinar_email_invalid");
            }

            // Anyone may send this form and it sends mail: a few per address and per mailbox (docs/00 D60).
            if (!await limit.TryTakeAsync("webinar", request.ClientAddress, email))
            {
                throw new AppException(429, "rate_limited");
            }
        }
        else
        {
            throw AppException.Unauthorized("webinar_sign_in_required");
        }

        if (!WebinarRules.Open(webinar, meeting, clock.GetUtcNow()))
        {
            throw AppException.Conflict("webinar_registration_closed");
        }

        var answers = request.Answers ?? new Dictionary<string, string>();
        var questions = WebinarRules.Questions(webinar.Questions);
        if (questions.Any(q => q.Required && string.IsNullOrWhiteSpace(answers.GetValueOrDefault(q.Id)))
            || answers.Keys.Any(k => questions.All(q => q.Id != k))
            || questions.Any(q => !string.IsNullOrWhiteSpace(answers.GetValueOrDefault(q.Id)) && !WebinarRules.Fits(q, answers[q.Id])))
        {
            throw AppException.BadRequest("webinar_answers_invalid");
        }

        email = email.ToLowerInvariant();
        // One registration of this webinar at a time: the last seat goes to one person (BUG-078).
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"webinar:" + meeting.Id.ToString("N")}, 0))", ct);
        if (await db.WebinarRegistrations.AnyAsync(r => r.MeetingId == meeting.Id && r.Email == email && r.Status != RegistrationStatus.Cancelled && !r.Presenter, ct))
        {
            throw AppException.Conflict("webinar_already_registered");
        }

        var registration = new WebinarRegistration
        {
            MeetingId = meeting.Id, Name = name, Email = email, UserId = userId, TokenHash = WebinarRules.Hash(WebinarRules.NewToken()),
            Answers = JsonSerializer.Serialize(answers.ToDictionary(a => a.Key, a => a.Value.Trim()), WebinarRules.Json),
        };
        db.WebinarRegistrations.Add(registration);
        var full = webinar.Capacity is { } cap && await lookup.TakenAsync(meeting.Id, ct) >= cap;
        if (webinar.RequireApproval)
        {
            registration.Status = RegistrationStatus.Pending;
            registrations.Notify(meeting, registration, MeetingMailMethods.Pending);
        }
        else if (full)
        {
            registration.Status = webinar.Waitlist ? RegistrationStatus.Waitlisted : throw AppException.Conflict("webinar_full");
            registrations.Notify(meeting, registration, MeetingMailMethods.Waitlisted);
        }
        else
        {
            await registrations.ConfirmAsync(meeting, registration, ct);
        }

        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error))
        {
            throw AppException.Conflict("webinar_already_registered");
        }

        return registration.Status;
    }
}

public sealed class CancelWebinarRegistrationHandler(BlueChatDbContext db, WebinarLookup lookup, WebinarRegistrations registrations)
    : IRequestHandler<CancelWebinarRegistration>
{
    public async Task Handle(CancelWebinarRegistration request, CancellationToken ct)
    {
        var (meeting, webinar) = await lookup.FindAsync(request.Code, ct);
        var hash = WebinarRules.Hash(request.Token ?? "");
        var registration = await db.WebinarRegistrations.FirstOrDefaultAsync(r => r.MeetingId == meeting.Id && r.TokenHash == hash
            && r.Status == RegistrationStatus.Registered, ct) ?? throw AppException.NotFound("webinar_registration_not_found");
        registration.Status = RegistrationStatus.Cancelled;
        await registrations.WithdrawAsync(meeting, registration, ct);
        await db.SaveChangesAsync(ct); // the seat is free before anyone moves up into it
        await registrations.PromoteAsync(meeting, webinar, ct);
        await db.SaveChangesAsync(ct);
    }
}

public sealed class GetWebinarRegistrationsHandler(BlueChatDbContext db, MeetingAccess access, TimeProvider clock)
    : IRequestHandler<GetWebinarRegistrations, IReadOnlyList<WebinarRegistrationDto>>
{
    public async Task<IReadOnlyList<WebinarRegistrationDto>> Handle(GetWebinarRegistrations request, CancellationToken ct)
    {
        var meeting = await access.RequireOrganizerAsync(request.MeetingId, ct);
        var registrations = await db.WebinarRegistrations.AsNoTracking().Where(r => r.MeetingId == request.MeetingId && !r.Presenter).OrderBy(r => r.CreatedAt).ToListAsync(ct);
        // Who came (T-188): people of the organisation by their account, others as the guest their link makes them (the registration's id).
        var attendees = registrations.Select(r => r.UserId ?? r.Id).ToList();
        var now = clock.GetUtcNow();
        var stretches = await (from a in db.CallAttendance.AsNoTracking()
                               join c in db.Calls.AsNoTracking() on a.CallId equals c.Id
                               where c.ConversationId == meeting.ConversationId && attendees.Contains(a.UserId)
                               select new { a.UserId, a.JoinedAt, a.LeftAt, c.EndedAt }).ToListAsync(ct);
        var seconds = stretches.GroupBy(s => s.UserId).ToDictionary(g => g.Key,
            g => Math.Max(0, (int)g.Sum(s => ((s.LeftAt ?? s.EndedAt ?? now) - s.JoinedAt).TotalSeconds)));
        return registrations.Select(r => new WebinarRegistrationDto(r.Id, r.Name, r.Email, r.Status, r.CreatedAt,
            JsonSerializer.Deserialize<Dictionary<string, string>>(r.Answers, WebinarRules.Json) ?? [],
            seconds.TryGetValue(r.UserId ?? r.Id, out var s) ? s : null)).ToList();
    }
}

public sealed class AnswerWebinarRegistrationHandler(BlueChatDbContext db, MeetingAccess access, WebinarRegistrations registrations, WebinarLookup lookup)
    : IRequestHandler<AnswerWebinarRegistration, WebinarRegistrationDto>
{
    public async Task<WebinarRegistrationDto> Handle(AnswerWebinarRegistration request, CancellationToken ct)
    {
        var meeting = await access.RequireOrganizerAsync(request.MeetingId, ct);
        var webinar = await db.Webinars.FirstOrDefaultAsync(w => w.MeetingId == meeting.Id, ct) ?? throw AppException.NotFound("webinar_not_found");
        var registration = await db.WebinarRegistrations.FirstOrDefaultAsync(r => r.Id == request.RegistrationId && r.MeetingId == meeting.Id && !r.Presenter, ct)
            ?? throw AppException.NotFound("webinar_registration_not_found");
        var wasSeated = registration.Status == RegistrationStatus.Registered;
        switch (request.Status)
        {
            case RegistrationStatus.Registered when registration.Status is RegistrationStatus.Pending or RegistrationStatus.Waitlisted:
                if (webinar.Capacity is { } cap && await lookup.TakenAsync(meeting.Id, ct) >= cap)
                {
                    throw AppException.Conflict("webinar_full");
                }

                await registrations.ConfirmAsync(meeting, registration, ct);
                break;
            case RegistrationStatus.Rejected when registration.Status is RegistrationStatus.Pending or RegistrationStatus.Waitlisted:
            case RegistrationStatus.Cancelled when registration.Status is not RegistrationStatus.Cancelled:
                if (wasSeated)
                {
                    await registrations.WithdrawAsync(meeting, registration, ct);
                }
                else if (request.Status == RegistrationStatus.Rejected)
                {
                    registrations.Notify(meeting, registration, MeetingMailMethods.Rejected);
                }

                registration.Status = request.Status;
                break;
            default:
                throw AppException.BadRequest("webinar_registration_invalid");
        }

        await db.SaveChangesAsync(ct);
        if (wasSeated && registration.Status != RegistrationStatus.Registered)
        {
            await registrations.PromoteAsync(meeting, webinar, ct);
            await db.SaveChangesAsync(ct);
        }

        return new WebinarRegistrationDto(registration.Id, registration.Name, registration.Email, registration.Status, registration.CreatedAt,
            JsonSerializer.Deserialize<Dictionary<string, string>>(registration.Answers, WebinarRules.Json) ?? []);
    }
}

public sealed class ExportWebinarRegistrationsHandler(BlueChatDbContext db, IMediator mediator) : IRequestHandler<ExportWebinarRegistrations, string>
{
    public async Task<string> Handle(ExportWebinarRegistrations request, CancellationToken ct)
    {
        var rows = await mediator.Send(new GetWebinarRegistrations(request.MeetingId), ct);
        var questions = WebinarRules.Questions(await db.Webinars.AsNoTracking().Where(w => w.MeetingId == request.MeetingId).Select(w => w.Questions).FirstAsync(ct));
        var csv = new StringBuilder("﻿");
        csv.Append("Name,Email,Status,Registered,Attended (s)");
        foreach (var q in questions)
        {
            csv.Append(',').Append(CsvCells.Text(q.Label));
        }

        csv.Append("\r\n");
        foreach (var r in rows)
        {
            csv.Append(CsvCells.Text(r.Name)).Append(',').Append(CsvCells.Text(r.Email)).Append(',').Append(r.Status).Append(',')
                .Append(CsvCells.Time(r.RegisteredAt)).Append(',').Append(r.AttendedSeconds?.ToString(CultureInfo.InvariantCulture) ?? "");
            foreach (var q in questions)
            {
                csv.Append(',').Append(CsvCells.Text(r.Answers.GetValueOrDefault(q.Id)));
            }

            csv.Append("\r\n");
        }

        return csv.ToString();
    }
}

/// <summary>An event of my organisation to discover (T-863, T-1042). <paramref name="Live"/>: a town hall that has started.
/// <paramref name="MyRegistration"/>: where my registration stands, if I have one (T-1043).</summary>
public sealed record DiscoverableEventDto(Guid MeetingId, string Title, DateTimeOffset StartAt, DateTimeOffset EndAt, string JoinCode, string OrganizerName,
    bool RegistrationOpen, MeetingType Type, string? DescriptionHtml, bool Live, RegistrationStatus? MyRegistration, Guid? RecordingId = null);

/// <summary>
/// The Events app's Discover tab (T-863; Microsoft Support "Get started with the Microsoft Teams Events app", read 2026-12-21: "In the Discover
/// tab, attendees can find events they're registered for, explore new events"): the organisation's published, not cancelled webinars that have
/// not ended, soonest first, whether or not I am invited; anyone in the organisation may register for them (public and private alike).
/// Drafts (T-860) and those whose organisers do not show them there (T-1042) are left out. Town halls too (T-1042; "Discover events in the Microsoft Teams Events app", read 2026-12-31: "Find and register
/// for events you're eligible to attend."): those whose organisers show them there and that let the whole organisation in; not for guests. At
/// most 100. <paramref name="Past"/> (T-1044; Microsoft Support "Recap and manage past events in the Microsoft Teams Events app", read
/// 2026-12-31: Discover, "Catch up on past events"): instead the latest past town halls shown there whose recording is published.
/// </summary>
public sealed record GetDiscoverableEvents(bool Past = false) : IRequest<IReadOnlyList<DiscoverableEventDto>>;

public sealed class GetDiscoverableEventsHandler(BlueChatDbContext db, TimeProvider clock, ICurrentUser user) : IRequestHandler<GetDiscoverableEvents, IReadOnlyList<DiscoverableEventDto>>
{
    private const string Shown = """{"discoverable":true}""";
    private const string NotShown = """{"discoverable":false}""";

    public async Task<IReadOnlyList<DiscoverableEventDto>> Handle(GetDiscoverableEvents request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var guest = await BlueChat.Application.Features.People.GuestRules.IsGuestAsync(db, user, ct);
        if (request.Past)
        {
            return guest ? [] : await PastAsync(now, ct);
        }

        var coming = db.Meetings.AsNoTracking().Where(m => m.CancelledAt == null && m.EndAt > now);
        var webinars = await (from m in coming
                              join w in db.Webinars.AsNoTracking() on m.Id equals w.MeetingId
                              where m.Type == MeetingType.Webinar && w.PublishedAt != null && !EF.Functions.JsonContains(m.Options, NotShown)
                              orderby m.StartAt
                              select new { Meeting = m, Webinar = w }).Take(100).ToListAsync(ct);
        var townHalls = guest ? [] : (await coming.Where(m => m.Type == MeetingType.TownHall && EF.Functions.JsonContains(m.Options, Shown))
                .OrderBy(m => m.StartAt).Take(100).ToListAsync(ct))
            .Where(m => MeetingOptionsDto.Read(m.Options).LobbyBypass is LobbyBypass.Organization or LobbyBypass.Everyone).ToList();
        var found = webinars.Select(w => (w.Meeting, Open: WebinarRules.Open(w.Webinar, w.Meeting, now))).Concat(townHalls.Select(m => (Meeting: m, Open: false)))
            .OrderBy(f => f.Meeting.StartAt).Take(100).ToList();
        var organizerIds = found.Select(f => f.Meeting.OrganizerId).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => organizerIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        var ids = found.Select(f => f.Meeting.Id).ToList();
        var mine = (await db.WebinarRegistrations.AsNoTracking().Where(r => ids.Contains(r.MeetingId) && r.UserId == user.UserId && !r.Presenter
                && r.Status != RegistrationStatus.Cancelled).OrderBy(r => r.CreatedAt).Select(r => new { r.MeetingId, r.Status }).ToListAsync(ct))
            .GroupBy(r => r.MeetingId).ToDictionary(g => g.Key, g => (RegistrationStatus?)g.Last().Status);
        return found.Select(f => new DiscoverableEventDto(f.Meeting.Id, f.Meeting.Title, f.Meeting.StartAt, f.Meeting.EndAt, f.Meeting.JoinCode,
            names.GetValueOrDefault(f.Meeting.OrganizerId, ""), f.Open, f.Meeting.Type, f.Meeting.DescriptionHtml,
            f.Meeting.Type == MeetingType.TownHall && f.Meeting.EventStartedAt is not null, mine.GetValueOrDefault(f.Meeting.Id))).ToList();
    }

    private async Task<IReadOnlyList<DiscoverableEventDto>> PastAsync(DateTimeOffset now, CancellationToken ct)
    {
        var past = (await (from m in db.Meetings.AsNoTracking()
                           join u in db.Users.AsNoTracking() on m.OrganizerId equals u.Id
                           where m.CancelledAt == null && m.EndAt <= now && m.Type == MeetingType.TownHall && EF.Functions.JsonContains(m.Options, Shown)
                               && db.Recordings.Any(r => r.Id == m.PublishedRecordingId && r.Status == RecordingStatus.Ready)
                           orderby m.StartAt descending
                           select new { Meeting = m, u.DisplayName }).Take(100).ToListAsync(ct))
            .Where(p => MeetingOptionsDto.Read(p.Meeting.Options).LobbyBypass is LobbyBypass.Organization or LobbyBypass.Everyone);
        return past.Select(p => new DiscoverableEventDto(p.Meeting.Id, p.Meeting.Title, p.Meeting.StartAt, p.Meeting.EndAt, p.Meeting.JoinCode, p.DisplayName ?? "",
            false, p.Meeting.Type, p.Meeting.DescriptionHtml, false, null, p.Meeting.PublishedRecordingId)).ToList();
    }
}

/// <summary>
/// External presenters (T-864; Microsoft Support "Schedule a webinar in Microsoft Teams", read 2026-12-21: "Easily add up to 20 external
/// presenters to your webinar"; "they'll receive a unique join link that'll allow them to enter the webinar without waiting in the lobby";
/// "Select Copy to copy the link to your clipboard or Reload to regenerate a new one"): people from outside the organisation, by name and
/// address, each with their own link that makes them a presenter and passes the lobby. They take no seat and are not on the registration list.
/// Town halls too (Microsoft Support "Schedule a town hall in Microsoft Teams", read 2026-12-27: "Easily add up to 20 presenters from outside
/// your org to your town hall.").
/// </summary>
public static class ExternalPresenterRules
{
    public const int Max = 20;
}

public sealed record ExternalPresenterDto(Guid Id, string Name, string Email, string? Link);

public sealed record GetExternalPresenters(Guid MeetingId) : IRequest<IReadOnlyList<ExternalPresenterDto>>;

public sealed record AddExternalPresenter(Guid MeetingId, string Name, string Email) : IRequest<ExternalPresenterDto>;

/// <summary>"Reload": a new link, mailed again; the old one stops working.</summary>
public sealed record RenewExternalPresenterLink(Guid MeetingId, Guid PresenterId) : IRequest<ExternalPresenterDto>;

public sealed record RemoveExternalPresenter(Guid MeetingId, Guid PresenterId) : IRequest;

public sealed class AddExternalPresenterValidator : AbstractValidator<AddExternalPresenter>
{
    public AddExternalPresenterValidator()
    {
        RuleFor(r => r.Name).Must(n => !string.IsNullOrWhiteSpace(n) && n.Trim().Length <= 64).WithErrorCode("guest_name_invalid");
        RuleFor(r => r.Email).NotEmpty().MaximumLength(320).EmailAddress().WithErrorCode("guest_email_invalid");
    }
}

public sealed class ExternalPresenters(BlueChatDbContext db, MeetingAccess access, WebinarRegistrations registrations)
{
    public async Task<Meeting> OrganisedAsync(Guid meetingId, CancellationToken ct)
    {
        var meeting = await access.RequireOrganizerAsync(meetingId, ct);
        if (!EventThemes.IsEvent(meeting))
        {
            throw AppException.NotFound("webinar_not_found");
        }

        if (meeting.CancelledAt is not null)
        {
            throw AppException.Conflict("meeting_cancelled");
        }

        return meeting;
    }

    public async Task<WebinarRegistration> FindAsync(Meeting meeting, Guid id, CancellationToken ct) =>
        await db.WebinarRegistrations.FirstOrDefaultAsync(r => r.Id == id && r.MeetingId == meeting.Id && r.Presenter, ct)
        ?? throw AppException.NotFound("external_presenter_not_found");

    public ExternalPresenterDto Dto(Meeting meeting, WebinarRegistration presenter) =>
        new(presenter.Id, presenter.Name, presenter.Email, registrations.LinkOf(meeting, presenter));
}

public sealed class GetExternalPresentersHandler(BlueChatDbContext db, MeetingAccess access, ExternalPresenters presenters)
    : IRequestHandler<GetExternalPresenters, IReadOnlyList<ExternalPresenterDto>>
{
    public async Task<IReadOnlyList<ExternalPresenterDto>> Handle(GetExternalPresenters request, CancellationToken ct)
    {
        var meeting = await access.RequireOrganizerAsync(request.MeetingId, ct);
        return (await db.WebinarRegistrations.AsNoTracking().Where(r => r.MeetingId == meeting.Id && r.Presenter).OrderBy(r => r.CreatedAt).ToListAsync(ct))
            .Select(r => presenters.Dto(meeting, r)).ToList();
    }
}

public sealed class AddExternalPresenterHandler(BlueChatDbContext db, ExternalPresenters presenters, WebinarRegistrations registrations)
    : IRequestHandler<AddExternalPresenter, ExternalPresenterDto>
{
    public async Task<ExternalPresenterDto> Handle(AddExternalPresenter request, CancellationToken ct)
    {
        var meeting = await presenters.OrganisedAsync(request.MeetingId, ct);
        var email = request.Email.Trim().ToLowerInvariant();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"webinar:" + meeting.Id.ToString("N")}, 0))", ct);
        var existing = await db.WebinarRegistrations.Where(r => r.MeetingId == meeting.Id && r.Presenter).Select(r => r.Email).ToListAsync(ct);
        if (existing.Contains(email))
        {
            throw AppException.Conflict("external_presenter_exists");
        }

        if (existing.Count >= ExternalPresenterRules.Max)
        {
            throw AppException.BadRequest("external_presenters_full");
        }

        var presenter = new WebinarRegistration
        {
            MeetingId = meeting.Id, Name = request.Name.Trim(), Email = email, Presenter = true, Status = RegistrationStatus.Registered, TokenHash = [],
        };
        registrations.NewLink(presenter);
        db.WebinarRegistrations.Add(presenter);
        registrations.InvitePresenter(meeting, presenter);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return presenters.Dto(meeting, presenter);
    }
}

public sealed class RenewExternalPresenterLinkHandler(BlueChatDbContext db, ExternalPresenters presenters, WebinarRegistrations registrations)
    : IRequestHandler<RenewExternalPresenterLink, ExternalPresenterDto>
{
    public async Task<ExternalPresenterDto> Handle(RenewExternalPresenterLink request, CancellationToken ct)
    {
        var meeting = await presenters.OrganisedAsync(request.MeetingId, ct);
        var presenter = await presenters.FindAsync(meeting, request.PresenterId, ct);
        registrations.NewLink(presenter);
        registrations.InvitePresenter(meeting, presenter);
        await db.SaveChangesAsync(ct);
        return presenters.Dto(meeting, presenter);
    }
}

public sealed class RemoveExternalPresenterHandler(BlueChatDbContext db, ExternalPresenters presenters, WebinarRegistrations registrations)
    : IRequestHandler<RemoveExternalPresenter>
{
    public async Task Handle(RemoveExternalPresenter request, CancellationToken ct)
    {
        var meeting = await presenters.OrganisedAsync(request.MeetingId, ct);
        var presenter = await presenters.FindAsync(meeting, request.PresenterId, ct);
        await registrations.RemovePresenterAsync(meeting, presenter, ct);
        // One in the call now loses their place.
        var call = await db.Calls.Where(c => c.ConversationId == meeting.ConversationId && c.State != CallState.Ended).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
        if (call is { } callId)
        {
            foreach (var participant in await db.CallParticipants.Where(p => p.CallId == callId && p.UserId == presenter.Id).ToListAsync(ct))
            {
                participant.Response = CallResponse.Denied;
            }
        }

        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// Presenters on the event site (T-865; Microsoft Support "Schedule a webinar in Microsoft Teams", read 2026-12-21: "the first six presenters
/// in the presenter list will appear on the event site"; "To top", "To bottom", "Hide from attendees"): the webinar's presenters of the
/// organisation and its external presenters (T-864), in the organiser's order (new ones last), each shown or hidden.
/// </summary>
public sealed record SitePresenterDto(Guid Id, string Name, bool External, bool Hidden, string? Title = null, string? Bio = null, bool Photo = false);

/// <summary>A presenter's bio (T-868; Microsoft Support "Customize a webinar in Microsoft Teams", read 2026-12-21: "Give attendees more
/// information about webinar presenters by adding presenter bios and photos"): a title line, a few paragraphs, a photo.</summary>
public sealed record PresenterBio(string? Title, string? Bio, Guid? PhotoFileId);

public sealed record SitePresentersLayout(IReadOnlyList<Guid>? Order, IReadOnlyList<Guid>? Hidden, IReadOnlyDictionary<Guid, PresenterBio>? Bios = null);

/// <summary><paramref name="KeepPhoto"/>: the photo it has stays (the page never sees its file); otherwise <paramref name="PhotoFileId"/> or none.</summary>
public sealed record SetPresenterBio(Guid MeetingId, Guid PresenterId, string? Title, string? Bio, Guid? PhotoFileId, bool KeepPhoto = false)
    : IRequest<IReadOnlyList<SitePresenterDto>>;

/// <summary>A presenter's photo on the event site (T-868), for anyone with the code.</summary>
public sealed record GetPresenterPhoto(string Code, Guid PresenterId) : IRequest<BlueChat.Infrastructure.Storage.StoredObject>;

public sealed class SetPresenterBioValidator : AbstractValidator<SetPresenterBio>
{
    public SetPresenterBioValidator()
    {
        RuleFor(r => r.Title).MaximumLength(SitePresenterList.MaxTitle);
        RuleFor(r => r.Bio).MaximumLength(SitePresenterList.MaxBio);
    }
}

public sealed record GetSitePresenters(Guid MeetingId) : IRequest<IReadOnlyList<SitePresenterDto>>;

public sealed record SaveSitePresenters(Guid MeetingId, IReadOnlyList<Guid> Order, IReadOnlyList<Guid> Hidden) : IRequest<IReadOnlyList<SitePresenterDto>>;

public sealed class SaveSitePresentersValidator : AbstractValidator<SaveSitePresenters>
{
    public SaveSitePresentersValidator()
    {
        RuleFor(r => r.Order).NotNull().Must(o => o.Count <= 200);
        RuleFor(r => r.Hidden).NotNull().Must(o => o.Count <= 200);
    }
}

internal static class SitePresenterList
{
    public const int Shown = 6;
    public const int MaxTitle = 100;
    public const int MaxBio = 1000;

    public static SitePresentersLayout Layout(Webinar webinar) =>
        JsonSerializer.Deserialize<SitePresentersLayout>(webinar.SitePresenters, WebinarRules.Json) ?? new SitePresentersLayout(null, null);

    public static async Task<IReadOnlyList<SitePresenterDto>> OfAsync(BlueChatDbContext db, Meeting meeting, Webinar webinar, CancellationToken ct)
    {
        var ids = MeetingOptionsDto.Read(meeting.Options).PresenterIds;
        // Read across the query filter: the page is also served to people of other organisations.
        var users = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.TenantId == meeting.TenantId && ids.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        var external = await db.WebinarRegistrations.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.TenantId == meeting.TenantId && r.MeetingId == meeting.Id && r.Presenter && r.DeletedAt == null).OrderBy(r => r.CreatedAt)
            .Select(r => new { r.Id, r.Name }).ToListAsync(ct);
        var all = ids.Where(users.ContainsKey).Select(id => (Id: id, Name: users[id], External: false))
            .Concat(external.Select(r => (r.Id, r.Name, External: true))).ToList();
        var layout = Layout(webinar);
        var bios = layout.Bios ?? new Dictionary<Guid, PresenterBio>();
        var order = (layout.Order ?? []).Select((id, i) => (id, i)).GroupBy(x => x.id).ToDictionary(g => g.Key, g => g.First().i);
        var hidden = (layout.Hidden ?? []).ToHashSet();
        return all.Select((p, i) => (p, i)).OrderBy(x => order.TryGetValue(x.p.Id, out var at) ? at : int.MaxValue).ThenBy(x => x.i)
            .Select(x => bios.GetValueOrDefault(x.p.Id) is { } bio
                ? new SitePresenterDto(x.p.Id, x.p.Name, x.p.External, hidden.Contains(x.p.Id), bio.Title, bio.Bio, bio.PhotoFileId is not null)
                : new SitePresenterDto(x.p.Id, x.p.Name, x.p.External, hidden.Contains(x.p.Id))).ToList();
    }
}

public sealed class GetSitePresentersHandler(BlueChatDbContext db, MeetingAccess access) : IRequestHandler<GetSitePresenters, IReadOnlyList<SitePresenterDto>>
{
    public async Task<IReadOnlyList<SitePresenterDto>> Handle(GetSitePresenters request, CancellationToken ct)
    {
        var meeting = await access.RequireOrganizerAsync(request.MeetingId, ct);
        var webinar = await db.Webinars.AsNoTracking().FirstOrDefaultAsync(w => w.MeetingId == meeting.Id, ct) ?? throw AppException.NotFound("webinar_not_found");
        return await SitePresenterList.OfAsync(db, meeting, webinar, ct);
    }
}

public sealed class SaveSitePresentersHandler(BlueChatDbContext db, MeetingAccess access) : IRequestHandler<SaveSitePresenters, IReadOnlyList<SitePresenterDto>>
{
    public async Task<IReadOnlyList<SitePresenterDto>> Handle(SaveSitePresenters request, CancellationToken ct)
    {
        var meeting = await access.RequireOrganizerAsync(request.MeetingId, ct);
        var webinar = await db.Webinars.FirstOrDefaultAsync(w => w.MeetingId == meeting.Id, ct) ?? throw AppException.NotFound("webinar_not_found");
        // Only the webinar's own presenters are kept; someone taken off since drops out.
        var known = (await SitePresenterList.OfAsync(db, meeting, webinar, ct)).Select(p => p.Id).ToHashSet();
        webinar.SitePresenters = JsonSerializer.Serialize(SitePresenterList.Layout(webinar) with
        {
            Order = request.Order.Where(known.Contains).Distinct().ToList(), Hidden = request.Hidden.Where(known.Contains).Distinct().ToList(),
        }, WebinarRules.Json);
        await db.SaveChangesAsync(ct);
        return await SitePresenterList.OfAsync(db, meeting, webinar, ct);
    }
}

public sealed class SetPresenterBioHandler(BlueChatDbContext db, MeetingAccess access, ICurrentUser currentUser) : IRequestHandler<SetPresenterBio, IReadOnlyList<SitePresenterDto>>
{
    public async Task<IReadOnlyList<SitePresenterDto>> Handle(SetPresenterBio request, CancellationToken ct)
    {
        var meeting = await access.RequireOrganizerAsync(request.MeetingId, ct);
        var webinar = await db.Webinars.FirstOrDefaultAsync(w => w.MeetingId == meeting.Id, ct) ?? throw AppException.NotFound("webinar_not_found");
        if (!(await SitePresenterList.OfAsync(db, meeting, webinar, ct)).Any(p => p.Id == request.PresenterId))
        {
            throw AppException.NotFound("external_presenter_not_found");
        }

        var layout = SitePresenterList.Layout(webinar);
        var bios = new Dictionary<Guid, PresenterBio>(layout.Bios ?? new Dictionary<Guid, PresenterBio>());
        if (request.KeepPhoto)
        {
            request = request with { PhotoFileId = bios.GetValueOrDefault(request.PresenterId)?.PhotoFileId };
        }
        // The photo it already has stays allowed; a new one is an image of mine in the event's chat, as the banner (T-337).
        if (request.PhotoFileId is { } photo && bios.GetValueOrDefault(request.PresenterId)?.PhotoFileId != photo
            && !await db.Files.AnyAsync(file => file.Id == photo && file.ConversationId == meeting.ConversationId && file.UploadedBy == currentUser.UserId
                && file.Status == FileStatus.Ready && file.Inline && file.ContentType.StartsWith("image/") && file.Size <= EventThemes.MaxImageBytes, ct))
        {
            throw AppException.BadRequest("event_image_invalid");
        }

        string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        var bio = new PresenterBio(Clean(request.Title), Clean(request.Bio), request.PhotoFileId);
        if (bio is { Title: null, Bio: null, PhotoFileId: null })
        {
            bios.Remove(request.PresenterId);
        }
        else
        {
            bios[request.PresenterId] = bio;
        }

        webinar.SitePresenters = JsonSerializer.Serialize(layout with { Bios = bios }, WebinarRules.Json);
        await db.SaveChangesAsync(ct);
        return await SitePresenterList.OfAsync(db, meeting, webinar, ct);
    }
}

public sealed class GetPresenterPhotoHandler(BlueChatDbContext db, BlueChat.Infrastructure.Storage.IObjectStore objects, BcSettings settings)
    : IRequestHandler<GetPresenterPhoto, BlueChat.Infrastructure.Storage.StoredObject>
{
    public async Task<BlueChat.Infrastructure.Storage.StoredObject> Handle(GetPresenterPhoto request, CancellationToken ct)
    {
        var meeting = await db.Meetings.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(m => m.JoinCode == request.Code && m.DeletedAt == null && m.Type == MeetingType.Webinar, ct) ?? throw AppException.NotFound("event_image_not_found");
        var webinar = await db.Webinars.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(w => w.TenantId == meeting.TenantId && w.MeetingId == meeting.Id && w.DeletedAt == null, ct)
            ?? throw AppException.NotFound("event_image_not_found");
        // Only a presenter the site shows: a hidden one's photo is not given out either.
        var shown = (await SitePresenterList.OfAsync(db, meeting, webinar, ct)).Where(p => !p.Hidden).Take(SitePresenterList.Shown).Any(p => p.Id == request.PresenterId);
        var fileId = shown ? SitePresenterList.Layout(webinar).Bios?.GetValueOrDefault(request.PresenterId)?.PhotoFileId : null;
        if (fileId is null)
        {
            throw AppException.NotFound("event_image_not_found");
        }

        var file = await db.Files.IgnoreQueryFilters().Where(file => file.Id == fileId && file.TenantId == meeting.TenantId && file.DeletedAt == null)
            .Select(file => new { file.ObjectKey, file.ContentType }).SingleOrDefaultAsync(ct) ?? throw AppException.NotFound("event_image_not_found");
        var stored = await objects.GetAsync(settings.FilesBucket, file.ObjectKey, ct) ?? throw AppException.NotFound("event_image_not_found");
        return stored with { ContentType = file.ContentType };
    }
}

/// <summary>
/// Registration insights (T-870; Microsoft Support "Manage event registration in the Microsoft Teams Events app", read 2026-12-21: "Look at
/// how many people registered for your event, viewed the registration page, canceled their registrations, and more"): counts by status,
/// the event site's views and how many registrants came. <paramref name="Daily"/> (T-876): sign-ups per day in the event's time zone,
/// every status counted on the day the person signed up.
/// </summary>
public sealed record WebinarInsightsDto(int PageViews, int Registered, int Pending, int Waitlisted, int Rejected, int Cancelled, int Attended,
    IReadOnlyList<DailyRegistrationsDto> Daily);

public sealed record DailyRegistrationsDto(DateOnly Date, int Registrations);

public sealed record GetWebinarInsights(Guid MeetingId) : IRequest<WebinarInsightsDto>;

public sealed class GetWebinarInsightsHandler(BlueChatDbContext db, IMediator mediator) : IRequestHandler<GetWebinarInsights, WebinarInsightsDto>
{
    public async Task<WebinarInsightsDto> Handle(GetWebinarInsights request, CancellationToken ct)
    {
        // The organiser's own list (it checks they organise it), external presenters left out.
        var rows = await mediator.Send(new GetWebinarRegistrations(request.MeetingId), ct);
        var views = await db.Webinars.AsNoTracking().Where(w => w.MeetingId == request.MeetingId).Select(w => w.PageViews).FirstOrDefaultAsync(ct);
        var zoneId = await db.Meetings.AsNoTracking().Where(m => m.Id == request.MeetingId).Select(m => m.TimeZone).FirstOrDefaultAsync(ct);
        var zone = zoneId is not null && TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var found) ? found : TimeZoneInfo.Utc;
        var daily = rows.GroupBy(r => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(r.RegisteredAt, zone).DateTime))
            .OrderBy(g => g.Key).Select(g => new DailyRegistrationsDto(g.Key, g.Count())).ToList();
        int Count(RegistrationStatus status) => rows.Count(r => r.Status == status);
        return new WebinarInsightsDto(views, Count(RegistrationStatus.Registered), Count(RegistrationStatus.Pending), Count(RegistrationStatus.Waitlisted),
            Count(RegistrationStatus.Rejected), Count(RegistrationStatus.Cancelled), rows.Count(r => r.AttendedSeconds is not null), daily);
    }
}
