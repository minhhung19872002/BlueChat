using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using BlueChat.Infrastructure.Tenancy;
using BlueChat.Media;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Calls;

/// <summary>Where an anonymous guest stands: waiting for the meeting to start, in the lobby, let in (with a ticket) or turned away.</summary>
public enum GuestState
{
    NotStarted,
    Lobby,
    Admitted,
    Denied,

    /// <summary>The organiser's meeting policy asks for consent first (T-495): agree to <c>ConsentMessage</c>, then ask again.</summary>
    ConsentRequired,

    /// <summary>The meeting asks guests to verify their address (T-605): give it, and a one-time code is mailed.</summary>
    VerificationRequired,

    /// <summary>The code is on its way to the address given (T-605): send it back with the address.</summary>
    CodeSent,

    /// <summary>The organiser's meeting policy asks for a CAPTCHA (T-758): type the characters in <c>CaptchaImage</c>, then ask again.</summary>
    CaptchaRequired,
}

/// <summary>The guest's pass (kept by the browser for the next call) and, once let in, the call ticket.</summary>
public sealed record GuestJoinDto(string Pass, GuestState State, string Title, CallTicketDto? Ticket, string? ConsentMessage = null,
    /// <summary>In the lobby (T-732): the lobby chat sent since they arrived — a guest has no live events, so it comes with each answer.</summary>
    IReadOnlyList<LobbyMessageDto>? LobbyMessages = null,
    /// <summary>A CAPTCHA to solve (T-758), as a PNG data URL; a wrong answer brings a new one.</summary>
    string? CaptchaImage = null,
    /// <summary>When let in (T-804): whether to offer the feedback survey once the meeting ends (FeedbackSurveyForAnonymousUsers).</summary>
    bool Survey = false,
    /// <summary>When let in (T-1001): whether the meeting's chat is theirs to read, through <see cref="GetGuestChat"/>.</summary>
    bool Chat = false,
    /// <summary>In the lobby, "Show meeting info on join screen" (T-604): how many are in the meeting; null unless it is on and shown to everyone.</summary>
    int? PeopleIn = null,
    /// <summary>With the same option: whether the organiser is in the meeting yet.</summary>
    bool? OrganizerIn = null,
    /// <summary>With <c>ConsentMessage</c>: its title (T-1045); null: BlueChat's own.</summary>
    string? ConsentTitle = null);

/// <summary>
/// Someone without an account joins a meeting by its link with a name (T-178, docs/00 D47). The browser calls this again
/// (with its pass) while it waits; each call answers where they stand and, once let in, gives a fresh ticket.
/// </summary>
public sealed record GuestJoinMeeting(string Code, string Name, string Passcode, string? Pass, string? WebinarToken = null, string? ClientAddress = null,
    bool Consent = false, string? UserAgent = null, bool Automated = false, string? Email = null, string? EmailCode = null, string? Captcha = null,
    /// <summary>The secret of the meeting's link (T-1000): stands in for the passcode, and for nothing else.</summary>
    string? LinkSecret = null)
    : IRequest<GuestJoinDto>;

public sealed class GuestJoinMeetingValidator : AbstractValidator<GuestJoinMeeting>
{
    public GuestJoinMeetingValidator()
    {
        RuleFor(r => r.Code).NotEmpty().MaximumLength(32);
        // A webinar registrant's own link (T-187) names them and stands in for the passcode.
        RuleFor(r => r.Name).Must(n => n is not null && n.Trim().Length is > 0 and <= 64).When(r => r.WebinarToken is null).WithErrorCode("guest_name_invalid");
        RuleFor(r => r.Passcode).NotNull().MaximumLength(32).When(r => r.WebinarToken is null);
        RuleFor(r => r.WebinarToken).MaximumLength(100);
        RuleFor(r => r.LinkSecret).MaximumLength(64);
        RuleFor(r => r.Email).MaximumLength(320).EmailAddress().When(r => r.Email is not null).WithErrorCode("guest_email_invalid");
        RuleFor(r => r.EmailCode).MaximumLength(12);
        RuleFor(r => r.Captcha).MaximumLength(16);
    }
}

public sealed class GuestJoinMeetingHandler(BlueChatDbContext db, BlueChat.Infrastructure.Audit.AuditWriter audit, ITenantContext tenant, GuestPasses passes, IPolicyResolver policies, CallPlacement placement,
    CallTicketKeys keys, CallAccess access, GuestJoinLimit limit, TimeProvider clock, MediaNodes nodes) : IRequestHandler<GuestJoinMeeting, GuestJoinDto>
{
    public async Task<GuestJoinDto> Handle(GuestJoinMeeting request, CancellationToken ct)
    {
        // Join codes are unique across organisations: the code finds the meeting and with it the organisation.
        var digits = MeetingCodes.Normalize(request.Code);
        var meeting = digits.Length == 12
            ? await db.Meetings.IgnoreQueryFilters().FirstOrDefaultAsync(m => m.JoinCode == digits && m.DeletedAt == null, ct)
            : null;
        WebinarRegistration? registration = null;
        if (meeting is not null && request.WebinarToken is { } token)
        {
            var hash = BlueChat.Application.Features.Meetings.WebinarRules.Hash(token);
            registration = await db.WebinarRegistrations.IgnoreQueryFilters().FirstOrDefaultAsync(r => r.TenantId == meeting.TenantId
                && r.MeetingId == meeting.Id && r.TokenHash == hash && r.Status == RegistrationStatus.Registered && r.DeletedAt == null, ct);
        }

        // Guessing codes or passcodes is limited before any hashing (BUG-078). A link's secret cannot be guessed, so wrong ones count for the
        // address alone: old links opened after a renewal, or someone guessing passcodes, do not close the meeting to those with the right link.
        var limited = request.LinkSecret is { Length: > 0 } ? null : meeting?.Id;
        if (!await limit.MayTryAsync(request.ClientAddress, limited))
        {
            throw new AppException(429, "rate_limited");
        }

        // An unknown code costs the same hashing as a wrong passcode, so timing does not tell which codes exist.
        var secretOk = request.LinkSecret is { Length: > 0 } secret ? BlueChat.Infrastructure.Meetings.MeetingJoinSecrets.Matches(meeting, secret)
            : MeetingRules.PasscodeMatches((request.Passcode ?? "").Trim(), meeting?.PasscodeHash ?? MeetingRules.UnknownPasscodeHash);
        if (meeting is null || (registration is null && meeting.Type != MeetingType.TownHall && !secretOk))
        {
            await limit.FailedAsync(request.ClientAddress, limited);
            throw AppException.NotFound("meeting_not_found"); // a wrong passcode or link reads like a wrong link
        }

        tenant.Set(meeting.TenantId, null);
        if (meeting.CancelledAt is not null)
        {
            throw AppException.Conflict("meeting_cancelled");
        }

        await BlueChat.Application.Features.Meetings.MeetingExpiry.RequireAsync(db, meeting, clock.GetUtcNow(), ct);

        // "Participants who try to join an end-to-end encrypted meeting from one of these platforms are blocked." (T-791): a guest's page has
        // no key of its own to take part with.
        if (MeetingOptionsDto.Read(meeting.Options).EndToEndEncryption)
        {
            throw AppException.Forbidden("meeting_end_to_end");
        }

        // "Anonymous users can join a meeting unverified": the organiser's meeting policy decides; for webinars and town halls
        // their events policy must let everyone in too (docs/00 D63). An external presenter (T-864) was invited by name, whoever may attend.
        var presenter = registration?.Presenter == true;
        var events = meeting.Type is MeetingType.Webinar or MeetingType.TownHall ? await policies.EventsAsync(meeting.OrganizerId, ct) : null;
        var meetingPolicy = await policies.MeetingAsync(meeting.OrganizerId, ct);
        if (!meetingPolicy.AllowAnonymousUsersToJoinMeeting
            || (meeting.Type == MeetingType.TownHall && !presenter && events!.TownhallEventAttendeeAccess != EventAccess.Everyone)
            || (meeting.Type == MeetingType.Webinar && !presenter && events!.EventAccessType != EventAccess.Everyone))
        {
            throw AppException.Forbidden("anonymous_join_disabled");
        }

        // A webinar made private since its outside registrants got their links: they no longer get in (BUG-078).
        if (meeting.Type == MeetingType.Webinar && !presenter
            && await db.Webinars.IgnoreQueryFilters().FirstOrDefaultAsync(w => w.TenantId == meeting.TenantId && w.MeetingId == meeting.Id && w.DeletedAt == null, ct)
                is { } webinar && !BlueChat.Application.Features.Meetings.WebinarRules.OpenToEveryone(webinar, events!))
        {
            throw AppException.Forbidden("anonymous_join_disabled");
        }

        // A registrant is always the same guest (their registration's id), named as they registered.
        // A town hall's link needs no passcode, so one kept to the organisation takes no anonymous people at all (BUG-074).
        if (meeting.Type == MeetingType.TownHall && !presenter && MeetingOptionsDto.Read(meeting.Options).LobbyBypass != LobbyBypass.Everyone)
        {
            throw AppException.Forbidden("anonymous_join_disabled");
        }

        var name = registration?.Name ?? request.Name.Trim();
        var known = passes.Read(request.Pass);
        var (pass, sealedPass) = passes.Issue(meeting.TenantId, meeting.Id, registration?.Id ?? (known?.MeetingId == meeting.Id ? known.GuestId : null), name);
        // A CAPTCHA first when the organiser's policy asks for one (T-758); a registrant's own link already came to their address.
        if (registration is null && meetingPolicy.CaptchaVerificationForMeetingJoin == CaptchaVerification.AnonymousUsersAndUntrustedOrganizations
            && await GuestCaptchas.CheckAsync(db, meeting, pass.GuestId, request.Captcha, clock, ct) is { } picture)
        {
            return new GuestJoinDto(sealedPass, GuestState.CaptchaRequired, meeting.Title, null, CaptchaImage: picture);
        }

        // Verified guests only (T-605): a registrant's own link already came to their address.
        // The organiser's policy may turn anonymous authentication off (T-668), whatever the option says.
        if (registration is null && MeetingOptionsDto.Read(meeting.Options).VerifyGuests
            && meetingPolicy.AnonymousUserAuthenticationMethod == AnonymousAuthentication.OneTimePasscode
            && await GuestVerifying.CheckAsync(db, meeting, pass.GuestId, request.Email, request.EmailCode, clock, ct) is { } waiting)
        {
            return new GuestJoinDto(sealedPass, waiting, meeting.Title, null);
        }
        // Anonymous people wait until someone of the organisation has started the meeting, unless the organiser's meeting policy lets
        // them start it (T-645): the room then opens on the organiser's behalf, as when the organiser starts it.
        var call = await db.Calls.Where(c => c.ConversationId == meeting.ConversationId && c.State != CallState.Ended)
            .OrderByDescending(c => c.CreatedAt).FirstOrDefaultAsync(ct);
        if (call is null && meetingPolicy.AllowAnonymousUsersToStartMeeting && meeting.Type is not (MeetingType.Webinar or MeetingType.TownHall))
        {
            call = await StartAsync(meeting, ct);
        }

        if (call is null)
        {
            return new GuestJoinDto(sealedPass, GuestState.NotStarted, meeting.Title, null);
        }

        var options = MeetingOptionsDto.Read(meeting.Options);
        var participant = await db.CallParticipants.FirstOrDefaultAsync(p => p.CallId == call.Id && p.UserId == pass.GuestId, ct);
        // Pre-meeting consent (T-495), as for people with accounts (T-494): asked before the lobby, once per call.
        var consentNeeded = meetingPolicy.RequirePreMeetingConsent && participant?.ConsentedAt is null;
        if (consentNeeded && !request.Consent)
        {
            var (consentTitle, consentMessage) = meetingPolicy.ConsentFor(System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
            return new GuestJoinDto(sealedPass, GuestState.ConsentRequired, meeting.Title, null, consentMessage, ConsentTitle: consentTitle);
        }

        if (consentNeeded && participant is not null)
        {
            participant.ConsentedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
        }

        if (participant is null)
        {
            if (options.Locked)
            {
                throw AppException.Forbidden("meeting_locked");
            }

            // Automated participants (T-515): the organiser's policy decides whether they are looked for, wait to be let in, or are refused.
            var suspectedBot = meetingPolicy.ExternalBotAccessMode != ExternalBotAccessMode.AllowBots && BotSignals.Suspected(request.UserAgent, request.Automated);
            if (suspectedBot)
            {
                // On the organisation's detections report (T-525).
                var blocked = meetingPolicy.ExternalBotAccessMode == ExternalBotAccessMode.BlockDetectedBots;
                db.SecurityDetections.Add(new SecurityDetection
                {
                    Kind = blocked ? SecurityDetectionKind.BlockedBot : SecurityDetectionKind.SuspectedBot, CallId = call.Id,
                    Subject = SecurityDetection.Cut(name, SecurityDetectionRules.MaxSubject),
                    Detail = request.UserAgent is { Length: > 0 } agent ? SecurityDetection.Cut(agent, SecurityDetectionRules.MaxDetail)
                        : request.Automated ? "automated" : null,
                });
                if (blocked)
                {
                    await db.SaveChangesAsync(ct);
                    throw AppException.Forbidden("meeting_bots_blocked");
                }
            }

            // Only "Everyone" lets anonymous people past the lobby — and not once a guest has been removed or had their mic or
            // camera taken in this call: a guest who drops their pass comes back as someone new, so new guests wait (BUG-086).
            var guestsCurbed = await db.CallParticipants.AnyAsync(p => p.CallId == call.Id && p.GuestName != null
                && (p.Response == CallResponse.Denied || p.MicDisabled || p.CameraDisabled), ct);
            var waitsForStart = BlueChat.Application.Features.Meetings.TownHalls.HasGreenRoom(meeting, options) && meeting.EventStartedAt is null;
            participant = new CallParticipant
            {
                CallId = call.Id, UserId = pass.GuestId, GuestName = name, Role = presenter ? CallRole.Presenter : GuestRole(options), ConsentedAt = consentNeeded ? clock.GetUtcNow() : null,
                SuspectedBot = suspectedBot,
                LobbyAt = clock.GetUtcNow(), // the lobby chat from here on (T-711)
                // A suspected bot waits whatever the lobby settings say.
                Response = suspectedBot ? CallResponse.Lobby
                    // An external presenter's own link: "enter the webinar without waiting in the lobby" (T-864), the green room too.
                    : presenter ? CallResponse.Admitted
                    : options.LobbyBypass == LobbyBypass.Everyone && !guestsCurbed && !waitsForStart ? CallResponse.Admitted
                    // A registrant with their own link is always the same guest, so a curbed guest is not someone new (T-651).
                    : registration is not null && options.RegistrantsBypassLobby && meeting.Type == MeetingType.Webinar && !waitsForStart ? CallResponse.Admitted
                    // Nobody waits in the lobby (T-370): turned away at once.
                    : options.RejectLobby && !waitsForStart ? CallResponse.Denied : CallResponse.Lobby,
            };
            db.CallParticipants.Add(participant);
            try
            {
                await db.SaveChangesAsync(ct);
                await access.PublishAsync(call, "call.changed", ct); // the organiser sees who is waiting
            }
            catch (DbUpdateException error) when (BlueChat.Infrastructure.Identity.IdentityResolver.IsUniqueViolation(error))
            {
                // The same guest asked twice at once (the page on opening and a click, BUG-129): the other ask made their place.
                db.Entry(participant).State = EntityState.Detached;
                participant = await db.CallParticipants.FirstAsync(p => p.CallId == call.Id && p.UserId == pass.GuestId, ct);
            }
        }

        if (consentNeeded)
        {
            await audit.WriteAsync(ConsentAudit.Entry(meeting, call.Id, null, name), ct);
        }

        switch (participant.Response)
        {
            case CallResponse.Denied:
                return new GuestJoinDto(sealedPass, GuestState.Denied, meeting.Title, null);
            case CallResponse.Lobby or CallResponse.Pending:
                // Who waits does not bypass the lobby: the organiser's policy (T-618) must show it to everyone.
                var inRoom = options.ShowJoinInfo && meetingPolicy.AllowedUsersForMeetingDetails == BlueChat.Infrastructure.Policies.MeetingDetailsUsers.Everyone
                    ? await db.CallParticipants.Where(p => p.CallId == call.Id && p.Response == CallResponse.Joined).Select(p => p.UserId).ToListAsync(ct) : null;
                return new GuestJoinDto(sealedPass, GuestState.Lobby, meeting.Title, null,
                    LobbyMessages: participant.LobbyAt is { } since ? await LobbyChat.SinceAsync(db, call.Id, since, ct) : [],
                    PeopleIn: inRoom?.Count, OrganizerIn: inRoom?.Contains(meeting.OrganizerId));
        }

        var now = clock.GetUtcNow();
        var first = participant.JoinedAt is null;
        participant.Response = CallResponse.Joined;
        participant.JoinedAt ??= now;
        participant.ChatFromSequence ??= await db.Conversations.Where(c => c.Id == call.ConversationId).Select(c => (long?)c.NextSequence).FirstOrDefaultAsync(ct);
        // A role the organiser set during the meeting stays (BUG-086), as for people with accounts (BUG-079).
        if (!participant.RoleSetInMeeting || participant.Role is null)
        {
            participant.Role = presenter ? CallRole.Presenter : GuestRole(options);
        }

        await db.SaveChangesAsync(ct);
        if (first)
        {
            await access.PublishAsync(call, "call.changed", ct);
        }

        // A guest joins from a browser, which cannot keep captures out (T-592): voices only when the meeting prevents captures.
        var preventCapture = options.PreventScreenCapture && meeting.Type == MeetingType.Scheduled;
        // Watermarks (T-596): "anonymous participants" have "an audio-only experience" — a guest has no address to draw.
        var audioOnly = preventCapture || options.WatermarkSharedContent || options.WatermarkVideo;
        var recordingConsentNeeded = call.ConsentRequired && participant.RecordingConsent != true; // T-768
        var denied = await db.Tenants.AsNoTracking().AnyAsync(t => t.Id == meeting.TenantId && t.SimultaneousSharingOff, ct) ? (int)CallPermissions.ShareTogether : 0; // T-959
        if (participant.AudioOnly != audioOnly || participant.ConsentNeeded != recordingConsentNeeded || participant.PolicyDenied != denied)
        {
            participant.PolicyDenied = denied;
            participant.AudioOnly = audioOnly;
            participant.ConsentNeeded = recordingConsentNeeded;
            await db.SaveChangesAsync(ct);
        }

        var permissions = MeetingRooms.PermissionsFor(participant, options, await MeetingRooms.LimitsPresentersAsync(policies, meeting, options, ct));
        var expires = now.Add(CallTicket.Lifetime);
        var node = await placement.PlaceAsync(call, meeting, participant.Role, now);
        var ticket = await keys.SignAsync(new CallTicketClaims(call.Id, meeting.TenantId, pass.GuestId, name, permissions, node.Id,
            now.ToUnixTimeSeconds(), expires.ToUnixTimeSeconds(), Guid.NewGuid().ToString("N")));
        return new GuestJoinDto(sealedPass, GuestState.Admitted, meeting.Title,
            new CallTicketDto(call.Id, ticket, node.SignalUrl, pass.GuestId.ToString("N"), expires, participant.Role, permissions, meeting.Id, preventCapture, CartCaptions: options.CartCaptions),
            Survey: !await db.Tenants.AsNoTracking().Where(t => t.Id == meeting.TenantId).Select(t => t.GuestSurveysOff).FirstOrDefaultAsync(ct),
            Chat: GuestChats.Open(meeting, options, meetingPolicy));
    }

    /// <summary>Opens the meeting's room for an anonymous person (T-645), on the organiser's behalf; null when no media node is free. Two
    /// people starting it at once share one room.</summary>
    private async Task<Call?> StartAsync(Meeting meeting, CancellationToken ct)
    {
        if (await nodes.PickAsync() is not { } node)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        var call = new Call
        {
            ConversationId = meeting.ConversationId, Video = true, StartedBy = meeting.OrganizerId, NodeId = node.Id, State = CallState.Active, AnsweredAt = now,
        };
        db.Calls.Add(call);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (BlueChat.Infrastructure.Identity.IdentityResolver.IsUniqueViolation(error))
        {
            db.ChangeTracker.Clear();
            return await db.Calls.FirstAsync(c => c.ConversationId == meeting.ConversationId && c.State != CallState.Ended, ct);
        }

        // The meeting's chat shows that it has started, as when the organiser starts it.
        await access.PublishAsync(call, "call.changed", ct);
        return call;
    }

    /// <summary>Anonymous people present only when everyone may; otherwise they attend.</summary>
    private static CallRole GuestRole(MeetingOptionsDto options) => options.Presenters == Presenters.Everyone ? CallRole.Presenter : CallRole.Attendee;
}

/// <summary>
/// A guest's address checked with a one-time code (T-605): no address asks for one; an address without the code (or a new address)
/// mails a fresh code; the right code within ten minutes and five tries verifies the guest for this meeting. Codes are hashed with the
/// guest's id, and a new one is mailed at most once a minute.
/// </summary>
public static class GuestVerifying
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    public const int MaxAttempts = 5;

    private static readonly TimeSpan Resend = TimeSpan.FromMinutes(1);

    public static byte[] Hash(Guid guestId, string code) =>
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(guestId.ToString("N") + ":" + code));

    /// <summary>Null once the guest is verified; otherwise where they stand.</summary>
    public static async Task<GuestState?> CheckAsync(BlueChatDbContext db, Meeting meeting, Guid guestId, string? email, string? code, TimeProvider clock,
        CancellationToken ct)
    {
        var verification = await db.GuestVerifications.FirstOrDefaultAsync(v => v.MeetingId == meeting.Id && v.GuestId == guestId, ct);
        if (verification?.VerifiedAt is not null)
        {
            return null;
        }

        var address = email?.Trim();
        if (string.IsNullOrEmpty(address))
        {
            return GuestState.VerificationRequired;
        }

        var now = clock.GetUtcNow();
        var sameAddress = verification is not null && string.Equals(verification.Email, address, StringComparison.OrdinalIgnoreCase);
        var entered = code?.Trim();
        if (sameAddress && !string.IsNullOrEmpty(entered))
        {
            if (verification!.ExpiresAt <= now || verification.Attempts >= MaxAttempts)
            {
                throw AppException.BadRequest("guest_code_expired");
            }

            if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(verification.CodeHash, Hash(guestId, entered)))
            {
                verification.Attempts++;
                await db.SaveChangesAsync(ct);
                throw AppException.BadRequest("guest_code_invalid");
            }

            verification.VerifiedAt = now;
            await db.SaveChangesAsync(ct);
            return null;
        }

        // A code for this address went out a moment ago: wait for it.
        if (sameAddress && verification!.UpdatedAt > now - Resend && verification.ExpiresAt > now && verification.Attempts < MaxAttempts)
        {
            return GuestState.CodeSent;
        }

        var fresh = System.Security.Cryptography.RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        if (verification is null)
        {
            verification = new GuestVerification { MeetingId = meeting.Id, GuestId = guestId, Email = address, CodeHash = Hash(guestId, fresh) };
            db.GuestVerifications.Add(verification);
        }

        verification.Email = address;
        verification.CodeHash = Hash(guestId, fresh);
        verification.ExpiresAt = now + Lifetime;
        verification.Attempts = 0;
        verification.UpdatedAt = now;
        db.MeetingMails.Add(new MeetingMail
        {
            MeetingId = meeting.Id, Email = address, Method = "VERIFY", Sequence = meeting.IcsSequence, Passcode = fresh, NextAttemptAt = now,
        });
        await db.SaveChangesAsync(ct);
        return GuestState.CodeSent;
    }
}

/// <summary>
/// The CAPTCHA a guest solves before joining (T-758): one picture at a time, 10 minutes and 5 tries each; a wrong answer or an expired picture
/// brings a new one; once solved, the guest is not asked again in this meeting.
/// </summary>
public static class GuestCaptchas
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    public const int MaxAttempts = 5;

    public static byte[] Hash(Guid guestId, string answer) =>
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(guestId.ToString("N") + ":" + answer));

    /// <summary>Null once solved; otherwise the picture to solve, as a PNG data URL.</summary>
    public static async Task<string?> CheckAsync(BlueChatDbContext db, Meeting meeting, Guid guestId, string? typed, TimeProvider clock, CancellationToken ct)
    {
        var captcha = await db.GuestCaptchas.FirstOrDefaultAsync(c => c.MeetingId == meeting.Id && c.GuestId == guestId, ct);
        if (captcha?.PassedAt is not null)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        var answer = BlueChat.Infrastructure.Calls.CaptchaImage.Normalise(typed);
        if (captcha is not null && answer.Length > 0 && captcha.ExpiresAt > now && captcha.Attempts < MaxAttempts)
        {
            if (System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(captcha.AnswerHash, Hash(guestId, answer)))
            {
                captcha.PassedAt = now;
                await db.SaveChangesAsync(ct);
                return null;
            }
        }

        // A new picture: the first, after a wrong answer, or when asked for another.
        var fresh = BlueChat.Infrastructure.Calls.CaptchaImage.NewAnswer();
        if (captcha is null)
        {
            captcha = new GuestCaptcha { MeetingId = meeting.Id, GuestId = guestId, AnswerHash = Hash(guestId, fresh) };
            db.GuestCaptchas.Add(captcha);
        }

        captcha.Attempts = answer.Length > 0 ? captcha.Attempts + 1 : captcha.Attempts;
        if (captcha.Attempts >= MaxAttempts && captcha.ExpiresAt > now)
        {
            await db.SaveChangesAsync(ct);
            throw AppException.BadRequest("guest_captcha_attempts");
        }

        if (captcha.ExpiresAt <= now)
        {
            captcha.Attempts = 0;
        }

        captcha.AnswerHash = Hash(guestId, fresh);
        captcha.ExpiresAt = captcha.ExpiresAt > now ? captcha.ExpiresAt : now + Lifetime;
        await db.SaveChangesAsync(ct);
        return "data:image/png;base64," + Convert.ToBase64String(BlueChat.Infrastructure.Calls.CaptchaImage.Png(fresh));
    }
}
