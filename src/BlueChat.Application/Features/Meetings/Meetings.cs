using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Meetings;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

using BlueChat.Application.Features.Calls;

namespace BlueChat.Application.Features.Meetings;

/// <summary>Someone invited: from the organisation (UserId) or outside it (Email).</summary>
/// <param name="WholeSeries">Someone invited to one occurrence only (T-960) is invited to the whole series now; otherwise they keep their one.</param>
public sealed record MeetingInviteeInput(Guid? UserId, string? Email, bool Required = true, bool WholeSeries = false);

/// <param name="ProposedStartAt">The other time they propose (T-1007), for the organiser and themselves only.</param>
/// <param name="OnlyOccurrence">Invited to this occurrence of a series alone (T-747, T-960); null for all of it.</param>
/// <param name="AlsoOccurrences">The other single occurrences they are invited to (T-1014).</param>
public sealed record MeetingInviteeDto(Guid? UserId, string? Email, string? DisplayName, bool Required, MeetingResponse Response,
    DateTimeOffset? ProposedStartAt = null, DateTimeOffset? ProposedEndAt = null, DateTimeOffset? OnlyOccurrence = null,
    IReadOnlyList<DateTimeOffset>? AlsoOccurrences = null);

public sealed record MeetingDto(
    Guid Id,
    string Title,
    string? DescriptionHtml,
    DateTimeOffset StartAt,
    DateTimeOffset EndAt,
    string TimeZone,
    string? Recurrence,
    MeetingType Type,
    Guid OrganizerId,
    Guid ConversationId,
    string JoinCode,
    int Sequence,
    bool Cancelled,
    MeetingResponse? MyResponse,
    IReadOnlyList<MeetingInviteeDto> Invitees,
    DateTimeOffset? OccurrenceStart = null,
    DateTimeOffset? EventStartedAt = null,
    Guid? TeamId = null,
    Guid? ChannelId = null,
    MeetingShowAs MyShowAs = MeetingShowAs.Busy,
    // Minutes before it starts that I am reminded of it (T-1005), -1 for never; null as my settings say.
    int? MyReminder = null,
    // This occurrence alone is cancelled, not the whole series (T-457): it cannot be removed from a calendar on its own.
    bool OccurrenceCancelled = false,
    // A webinar or town hall I run or present in: its event group chat is mine to open (T-497).
    bool EventStaff = false,
    // The organisation's room it booked (T-511): everyone invited sees where it is.
    Guid? RoomId = null,
    string? RoomName = null,
    // Its room is released when nobody checked in this many minutes after the start (T-1049); whether someone did, or it was released.
    int? RoomReleaseMinutes = null,
    RoomCheckInState? RoomCheckIn = null,
    // "Enable Green room" (T-600): organisers and presenters gather first and attendees wait until it starts.
    bool GreenRoom = false,
    // "Manage what attendees see" in a scheduled meeting (T-601): attendees watch only who and what is brought on screen.
    bool ManagesAttendeeView = false,
    // My own colour categories for this meeting (T-727).
    IReadOnlyList<string>? MyCategories = null,
    // Its published recording (T-1044), for those a webinar's or town hall's is published to.
    Guid? PublishedRecordingId = null,
    // I registered for this webinar and have a seat (T-1043).
    bool Registered = false,
    // A webinar not published yet (T-860): its organiser's draft.
    bool EventDraft = false,
    // Who organises it (T-961).
    string? OrganizerName = null,
    // Where people meet (T-1006), beside the room it booked.
    string? Location = null,
    // Invitees may propose another time with their answer (T-1007).
    bool TimeProposals = false,
    // It lasts whole days (T-1008), the dates of its start and end in its own time zone.
    bool AllDay = false);

/// <summary>A new meeting, its passcode and the link to share (T-1000), which lets in without typing it; <see cref="GetMeetingJoinInfo"/> gives them again.</summary>
public sealed record CreatedMeetingDto(MeetingDto Meeting, string Passcode, string Link);

public static class MeetingRules
{
    public const int MaxInvitees = 1000;

    /// <summary>Each a person or an address, nobody twice, not too many.</summary>
    public static bool AreInvitees(IReadOnlyList<MeetingInviteeInput>? list) => list is not null && list.Count <= MaxInvitees
        && list.All(i => (i.UserId is { } id && id != Guid.Empty) ^ !string.IsNullOrWhiteSpace(i.Email))
        && list.Where(i => i.Email is not null).All(i => i.Email!.Length <= 320 && i.Email.Contains('@'))
        && list.Where(i => i.UserId is not null).Select(i => i.UserId).Distinct().Count() == list.Count(i => i.UserId is not null)
        && list.Where(i => i.Email is not null).Select(i => i.Email!.Trim().ToLowerInvariant()).Distinct().Count() == list.Count(i => i.Email is not null);
    /// <summary>As long as a call goes on at most (T-1019; Microsoft Learn "Meetings and events feature comparison", updated 2026-09-17: Duration "30 hours"
    /// for meetings and for events).</summary>
    public static readonly TimeSpan MaxLength = BlueChat.Infrastructure.Calls.CallSweep.MaxLength;
    public static readonly TimeSpan MaxAhead = TimeSpan.FromDays(2 * 366);

    /// <summary>Another time can be proposed (T-1007): a single meeting whose organiser has not turned it off. Not a series, where one time says too
    /// little, nor an event people register for.</summary>
    public static bool TakesProposals(Meeting meeting) => meeting is { Type: MeetingType.Scheduled, Recurrence: null, CancelledAt: null }
        && MeetingOptionsDto.Read(meeting.Options).AllowTimeProposals;

    /// <summary>No other time, or one still to come and as long as a meeting can be.</summary>
    public static bool CanPropose(ProposedTime? other, DateTimeOffset now) => other is null || (other.EndAt > other.StartAt
        && other.EndAt - other.StartAt <= TimeSpan.FromDays(WholeDays.Max) && other.StartAt > now && other.StartAt < now + MaxAhead);

    /// <summary>
    /// The RRULE subset BlueChat schedules (RFC 5545 §3.3.10): FREQ, INTERVAL, COUNT or UNTIL, BYDAY, BYMONTHDAY, BYSETPOS, BYMONTH —
    /// what Teams offers (daily, weekdays, weekly on days, monthly by date or by nth weekday, yearly). Only combinations <see cref="Recurrence"/>
    /// lays out as RFC 5545 reads them, so that invitees' calendars show the same days (BUG-277).
    /// </summary>
    private static readonly Regex Part = new(
        "^(FREQ=(DAILY|WEEKLY|MONTHLY|YEARLY)|INTERVAL=([1-9][0-9]?)|COUNT=([1-9][0-9]{0,2})|UNTIL=[0-9]{8}(T[0-9]{6}Z)?" +
        "|BYDAY=((-?[1-5])?(MO|TU|WE|TH|FR|SA|SU))(,(-?[1-5])?(MO|TU|WE|TH|FR|SA|SU))*|BYMONTHDAY=(-1|[1-9]|[12][0-9]|3[01])" +
        "|BYSETPOS=(-1|[1-5])|BYMONTH=([1-9]|1[0-2]))$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static bool IsRecurrence(string? rule)
    {
        if (rule is null)
        {
            return true;
        }

        var parts = rule.Split(';');
        var names = parts.Select(p => p.Split('=')[0]).ToList();
        return rule.Length <= 512 && parts.All(Part.IsMatch) && names.Distinct().Count() == names.Count
            && names.Contains("FREQ") && !(names.Contains("COUNT") && names.Contains("UNTIL"))
            && (parts.Contains("FREQ=MONTHLY") || parts.Contains("FREQ=YEARLY")
                ? !(names.Contains("BYDAY") && names.Contains("BYMONTHDAY")) && (names.Contains("BYDAY") || !names.Contains("BYSETPOS"))
                : !names.Contains("BYMONTHDAY") && !names.Contains("BYSETPOS") && !parts.Any(p => p.StartsWith("BYDAY=", StringComparison.Ordinal) && p.Any(char.IsAsciiDigit)))
            && (parts.Contains("FREQ=YEARLY") || !names.Contains("BYMONTH"))
            && parts.Where(p => p.StartsWith("UNTIL=", StringComparison.Ordinal)).All(p => DateTime.TryParseExact(p["UNTIL=".Length..].TrimEnd('Z'),
                ["yyyyMMdd", "yyyyMMdd'T'HHmmss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out _));
    }

    public static bool IsTimeZone(string zone) => zone.Length <= 64 && TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _);

    /// <summary>12 digits, the first not 0 (read aloud and typed on phones).</summary>
    public static string NewJoinCode() => RandomNumberGenerator.GetInt32(1, 10) + RandomNumberGenerator.GetString("0123456789", 11);

    /// <summary>6 characters without look-alikes (0/O, 1/l/I).</summary>
    public static string NewPasscode() => RandomNumberGenerator.GetString("ABCDEFGHJKMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789", 6);

    /// <summary>A passcode as the organiser's meeting policy wants it: 8 digits with "numeric-only meeting passcodes" (T-621).</summary>
    public static string NewPasscode(BlueChat.Infrastructure.Policies.PasscodeComplexity complexity) =>
        complexity == BlueChat.Infrastructure.Policies.PasscodeComplexity.NumericOnly ? RandomNumberGenerator.GetString("0123456789", 8) : NewPasscode();

    private const int Iterations = 100_000;

    /// <summary>PBKDF2-SHA256 with a random salt: "pbkdf2$iterations$salt$hash" (base64).</summary>
    public static string HashPasscode(string passcode)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(passcode, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public const int MaxLocation = 256;

    /// <summary>A place on one line, as every calendar shows it; none when nothing is left.</summary>
    public static string? CleanLocation(string? location) =>
        string.Join(' ', (location ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) is { Length: > 0 } place ? place : null;

    /// <summary>The same allow-list as message bodies (a webinar's description is shown to anyone with its link, BUG-078).</summary>
    public static string? CleanDescription(string? html) => string.IsNullOrWhiteSpace(html) ? null
        : BlueChat.Infrastructure.Chat.MessageContent.FromHtml(html, new Dictionary<Guid, string?>()).Html is { Length: > 0 } clean ? clean : null;

    /// <summary>A stored passcode hash no passcode matches, hashed against when a code is unknown (same cost, BUG-078).</summary>
    public static readonly string UnknownPasscodeHash = HashPasscode(Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24)));

    public static bool PasscodeMatches(string passcode, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2" || !int.TryParse(parts[1], out var iterations))
        {
            return false;
        }

        var expected = Convert.FromBase64String(parts[3]);
        var actual = Rfc2898DeriveBytes.Pbkdf2(passcode, Convert.FromBase64String(parts[2]), iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}

/// <summary>A meeting's times and rule as they are kept: a series starts on the first day its rule meets (<see cref="Recurrence.Align"/>).</summary>
internal static class SeriesTimes
{
    public static (DateTimeOffset StartAt, DateTimeOffset EndAt, string? Recurrence) Of(MeetingInput input, bool allDay)
    {
        var (start, end) = Of(input.StartAt, input.EndAt, input.TimeZone, allDay);
        return input.Recurrence is not { } rule ? (start, end, null)
            : Recurrence.Align(start, end, input.TimeZone, rule, allDay) ?? throw AppException.BadRequest("meeting_recurrence_empty");
    }

    /// <summary>The times as given, or the whole days they fall on (T-1008). Only whole days last longer than <see cref="MeetingRules.MaxLength"/>.</summary>
    public static (DateTimeOffset StartAt, DateTimeOffset EndAt) Of(DateTimeOffset start, DateTimeOffset end, string timeZone, bool allDay) =>
        allDay ? WholeDays.Of(start, end, TimeZoneInfo.FindSystemTimeZoneById(timeZone))
            : end - start <= MeetingRules.MaxLength ? (start, end) : throw AppException.BadRequest("meeting_time_invalid");
}

public abstract record MeetingInput(
    string Title,
    string? DescriptionHtml,
    DateTimeOffset StartAt,
    DateTimeOffset EndAt,
    string TimeZone,
    string? Recurrence,
    IReadOnlyList<MeetingInviteeInput> Invitees);

public sealed record CreateMeeting(
    string Title,
    string? DescriptionHtml,
    DateTimeOffset StartAt,
    DateTimeOffset EndAt,
    string TimeZone,
    string? Recurrence,
    IReadOnlyList<MeetingInviteeInput> Invitees,
    Guid? TeamId = null,
    Guid? ChannelId = null,
    Guid? TemplateId = null,
    Guid? LabelId = null,
    bool Instant = false,
    string? AgendaHtml = null,
    string? Location = null,
    bool AllDay = false,
    // Everyone who reads the channel is invited in person too (T-1027).
    bool InviteChannel = false)
    : MeetingInput(Title, DescriptionHtml, StartAt, EndAt, TimeZone, Recurrence, Invitees), IRequest<CreatedMeetingDto>;

/// <param name="Location">Where people meet (T-1006): null leaves it as it is, empty takes it away.</param>
/// <param name="AllDay">Whole days (T-1008): those its start and end fall on in the time zone; null leaves it as it is.</param>
public sealed record UpdateMeeting(
    Guid MeetingId,
    string Title,
    string? DescriptionHtml,
    DateTimeOffset StartAt,
    DateTimeOffset EndAt,
    string TimeZone,
    string? Recurrence,
    IReadOnlyList<MeetingInviteeInput> Invitees,
    string? AgendaHtml = null,
    int AgendaVersion = 0,
    string? Location = null,
    bool? AllDay = null)
    : MeetingInput(Title, DescriptionHtml, StartAt, EndAt, TimeZone, Recurrence, Invitees), IRequest<MeetingDto>;

public sealed record GetMeeting(Guid MeetingId) : IRequest<MeetingDto>;

/// <summary>The meetings I organise or am invited to that overlap [From, To); a recurring meeting once per occurrence.</summary>
public sealed record GetMyMeetings(DateTimeOffset From, DateTimeOffset To) : IRequest<IReadOnlyList<MeetingDto>>;

/// <summary>A channel's calendar (T-547; Microsoft Support "See all your meetings in Microsoft Teams", read 2026-12-14): "you and other
/// channel members will be able to view and join channel meetings"; it "only shows the events for a specific channel". Not for private
/// channels ("Channel calendars aren't currently available in private channels").</summary>
public sealed record GetChannelMeetings(Guid TeamId, Guid ChannelId, DateTimeOffset From, DateTimeOffset To) : IRequest<IReadOnlyList<MeetingDto>>;

public sealed record CancelMeeting(Guid MeetingId) : IRequest<MeetingDto>;

/// <summary>Accept, tentative or decline; "RSVP with note" (T-549) adds a note the organiser reads with the answer.</summary>
/// <summary>An answer to the meeting, or with <paramref name="OccurrenceStart"/> to that one occurrence of a series only (T-552).</summary>
/// <param name="Proposal">Another time, with a tentative answer or a decline (T-1007).</param>
public sealed record RespondToMeeting(Guid MeetingId, MeetingResponse Response, string? Note = null, DateTimeOffset? OccurrenceStart = null,
    DateTimeOffset? RepliedAt = null, ProposedTime? Proposal = null)
    : IRequest<MeetingDto>;

public sealed record ProposedTime(DateTimeOffset StartAt, DateTimeOffset EndAt);

/// <summary>The organiser moves the meeting to the time an invitee proposed (T-1007), as they saw it; someone invited by e-mail is named by their
/// address (T-1010).</summary>
public sealed record AcceptProposedTime(Guid MeetingId, Guid? UserId, string? Email, DateTimeOffset StartAt) : IRequest<MeetingDto>;

public abstract class MeetingInputValidator<T> : AbstractValidator<T>
    where T : MeetingInput
{
    protected MeetingInputValidator(TimeProvider clock)
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(256);
        RuleFor(x => x.DescriptionHtml).MaximumLength(32_000);
        // How long it may last depends on whether it is whole days (T-1008): SeriesTimes says so.
        RuleFor(x => x.EndAt).Must((x, end) => end > x.StartAt && end - x.StartAt <= TimeSpan.FromDays(WholeDays.Max)).WithErrorCode("meeting_time_invalid");
        RuleFor(x => x.StartAt).Must(start => start < clock.GetUtcNow() + MeetingRules.MaxAhead).WithErrorCode("meeting_time_invalid");
        RuleFor(x => x.TimeZone).NotEmpty().Must(MeetingRules.IsTimeZone).WithErrorCode("unknown_time_zone");
        RuleFor(x => x.Recurrence).Must(MeetingRules.IsRecurrence).WithErrorCode("meeting_recurrence_invalid");
        RuleFor(x => x.Invitees).NotNull().Must(MeetingRules.AreInvitees).WithErrorCode("meeting_invitees_invalid");
    }
}

public sealed class CreateMeetingValidator : MeetingInputValidator<CreateMeeting>
{
    public CreateMeetingValidator(TimeProvider clock) : base(clock)
    {
        // One channel, given whole (team and channel), or none.
        RuleFor(x => x).Must(x => (x.TeamId is null) == (x.ChannelId is null)).WithErrorCode("meeting_channel_invalid");
        RuleFor(x => x).Must(x => !x.InviteChannel || x.ChannelId is not null).WithErrorCode("meeting_channel_invalid");
        RuleFor(x => x.AgendaHtml).MaximumLength(BlueChat.Infrastructure.Chat.MessageContent.MaxHtmlLength).WithErrorCode("note_invalid");
        RuleFor(x => x.Location).MaximumLength(MeetingRules.MaxLocation);
    }
}

public sealed class UpdateMeetingValidator : MeetingInputValidator<UpdateMeeting>
{
    public UpdateMeetingValidator(TimeProvider clock) : base(clock)
    {
        RuleFor(x => x.AgendaHtml).MaximumLength(BlueChat.Infrastructure.Chat.MessageContent.MaxHtmlLength).WithErrorCode("note_invalid");
        RuleFor(x => x.Location).MaximumLength(MeetingRules.MaxLocation);
        RuleFor(x => x.AgendaVersion).GreaterThanOrEqualTo(0);
    }
}

/// <summary>Who may see a meeting, and the DTO as one of them sees it.</summary>
public sealed class MeetingAccess(BlueChatDbContext db, ICurrentUser currentUser)
{
    public Guid UserId => currentUser.UserId;

    public async Task<Meeting> RequireAsync(Guid meetingId, CancellationToken ct)
    {
        var meeting = await db.Meetings.FirstOrDefaultAsync(m => m.Id == meetingId, ct) ?? throw AppException.NotFound("meeting_not_found");
        var me = currentUser.UserId;
        if (meeting.OrganizerId != me
            && !await db.MeetingInvitees.AnyAsync(i => i.MeetingId == meetingId && i.UserId == me, ct)
            && !await db.ConversationMembers.AnyAsync(m => m.ConversationId == meeting.ConversationId && m.UserId == me && m.LeftAt == null, ct))
        {
            throw AppException.NotFound("meeting_not_found");
        }

        return meeting;
    }

    /// <summary>Who may open a meeting's recap: those who may see the meeting, and those it was shared with (T-881).</summary>
    public async Task<Meeting> RequireRecapAsync(Guid meetingId, CancellationToken ct)
    {
        var me = currentUser.UserId;
        if (await db.MeetingRecapShares.AnyAsync(s => s.MeetingId == meetingId && s.UserId == me, ct))
        {
            return await db.Meetings.FirstOrDefaultAsync(m => m.Id == meetingId, ct) ?? throw AppException.NotFound("meeting_not_found");
        }

        return await RequireAsync(meetingId, ct);
    }

    public async Task<Meeting> RequireOrganizerAsync(Guid meetingId, CancellationToken ct)
    {
        var meeting = await RequireAsync(meetingId, ct);
        return meeting.OrganizerId == currentUser.UserId ? meeting : throw AppException.Forbidden("meeting_organizer_only");
    }

    public async Task<IReadOnlyList<MeetingDto>> DtosAsync(IReadOnlyList<Meeting> meetings, CancellationToken ct)
    {
        var ids = meetings.Select(m => m.Id).ToList();
        var invitees = await db.MeetingInvitees.AsNoTracking().Where(i => ids.Contains(i.MeetingId)).ToListAsync(ct);
        var userIds = invitees.Where(i => i.UserId is not null).Select(i => i.UserId!.Value).Concat(meetings.Select(m => m.OrganizerId)).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        // A channel meeting's chat is its post's thread, reached through the channel (BUG-120).
        var channelIds = meetings.Where(m => m.ChannelId is not null).Select(m => m.ChannelId!.Value).Distinct().ToList();
        var teams = channelIds.Count == 0 ? new Dictionary<Guid, Guid>()
            : await db.Channels.AsNoTracking().Where(c => channelIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.TeamId, ct);
        var me = currentUser.UserId;
        var mineOf = await db.MeetingShowAs.AsNoTracking().Where(s => ids.Contains(s.MeetingId) && s.UserId == me)
            .ToDictionaryAsync(s => s.MeetingId, ct);
        var categories = await db.MeetingCategoryChoices.AsNoTracking().Where(c => ids.Contains(c.MeetingId) && c.UserId == me)
            .ToDictionaryAsync(c => c.MeetingId, c => (IReadOnlyList<string>)c.Categories.Split(',', StringSplitOptions.RemoveEmptyEntries), ct);
        var roomIds = meetings.Where(m => m.RoomId is not null).Select(m => m.RoomId!.Value).Distinct().ToList();
        var rooms = roomIds.Count == 0 ? new Dictionary<Guid, BookableRoom>()
            : await db.BookableRooms.AsNoTracking().Where(r => roomIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, ct);
        var webinarIds = meetings.Where(m => m.Type == MeetingType.Webinar).Select(m => m.Id).ToList();
        var drafts = webinarIds.Count == 0 ? new HashSet<Guid>()
            : (await db.Webinars.AsNoTracking().Where(w => webinarIds.Contains(w.MeetingId) && w.PublishedAt == null).Select(w => w.MeetingId).ToListAsync(ct)).ToHashSet();
        var registered = webinarIds.Count == 0 ? new HashSet<Guid>()
            : (await db.WebinarRegistrations.AsNoTracking().Where(r => webinarIds.Contains(r.MeetingId) && r.UserId == me && !r.Presenter
                && r.Status == RegistrationStatus.Registered).Select(r => r.MeetingId).ToListAsync(ct)).ToHashSet();
        // Published recordings (T-1044) that can still be watched.
        var published = webinarIds.Count == 0 ? new Dictionary<Guid, Guid>()
            : await db.Webinars.AsNoTracking().Where(w => webinarIds.Contains(w.MeetingId) && w.RecordingId != null).ToDictionaryAsync(w => w.MeetingId, w => w.RecordingId!.Value, ct);
        foreach (var townHall in meetings.Where(m => m is { Type: MeetingType.TownHall, PublishedRecordingId: not null }))
        {
            published[townHall.Id] = townHall.PublishedRecordingId!.Value;
        }

        var recordingIds = published.Values.ToList();
        var ready = recordingIds.Count == 0 ? new HashSet<Guid>()
            : (await db.Recordings.AsNoTracking().Where(r => recordingIds.Contains(r.Id) && r.Status == RecordingStatus.Ready).Select(r => r.Id).ToListAsync(ct)).ToHashSet();
        var dtos = meetings.Select(m =>
        {
            var mine = invitees.Where(i => i.MeetingId == m.Id).ToList();
            // A webinar's or town hall's audience sees itself among the invitees, not the other registrants (BUG-079).
            var shown = m.Type is MeetingType.Webinar or MeetingType.TownHall && !Organizers.Includes(m, me)
                && !MeetingOptionsDto.Read(m.Options).PresenterIds.Contains(me) ? mine.Where(i => i.UserId == me).ToList() : mine;
            return new MeetingDto(m.Id, m.Title, m.DescriptionHtml, m.StartAt, m.EndAt, m.TimeZone, m.Recurrence, m.Type, m.OrganizerId,
                m.ConversationId, m.JoinCode, m.IcsSequence, m.CancelledAt is not null,
                m.OrganizerId == me ? MeetingResponse.Accepted : mine.FirstOrDefault(i => i.UserId == me)?.Response,
                shown.OrderByDescending(i => i.Required).ThenBy(i => i.Email).Select(i => new MeetingInviteeDto(i.UserId, i.Email,
                    i.UserId is { } id ? names.GetValueOrDefault(id) : null, i.Required, i.Response,
                    m.OrganizerId == me || i.UserId == me ? i.ProposedStart : null, m.OrganizerId == me || i.UserId == me ? i.ProposedEnd : null, i.OnlyOccurrence, i.AlsoOccurrences)).ToList(), EventStartedAt: m.EventStartedAt,
                TeamId: m.ChannelId is { } channel && teams.TryGetValue(channel, out var team) ? team : null, ChannelId: m.ChannelId,
                MyShowAs: mineOf.GetValueOrDefault(m.Id)?.ShowAs ?? MeetingShowAs.Busy, MyReminder: mineOf.GetValueOrDefault(m.Id)?.ReminderMinutes,
                EventStaff: m.Type is MeetingType.Webinar or MeetingType.TownHall && OpenEventChatHandler.Staff(m).Contains(me),
                RoomId: m.RoomId is { } room && rooms.ContainsKey(room) ? room : null, RoomName: m.RoomId is { } named ? rooms.GetValueOrDefault(named)?.Name : null,
                RoomReleaseMinutes: m.RoomId is { } kept ? rooms.GetValueOrDefault(kept)?.ReleaseAfterMinutes : null,
                GreenRoom: m.Type == MeetingType.Scheduled && MeetingOptionsDto.Read(m.Options).GreenRoom,
                ManagesAttendeeView: m.Type == MeetingType.Scheduled && MeetingOptionsDto.Read(m.Options).ManageAttendeeView,
                MyCategories: categories.GetValueOrDefault(m.Id, []), EventDraft: drafts.Contains(m.Id), Registered: registered.Contains(m.Id),
                PublishedRecordingId: published.TryGetValue(m.Id, out var recording) && ready.Contains(recording) ? recording : null, OrganizerName: names.GetValueOrDefault(m.OrganizerId),
                Location: m.Location, TimeProposals: MeetingRules.TakesProposals(m), AllDay: m.AllDay);
        }).ToList();
        return await WithRoomCheckInsAsync(dtos, ct);
    }

    /// <summary>Whether someone checked in to the room each takes place in (T-1049); a time it was released at has no room any more. A whole
    /// series is left as it is: only its occurrences have a time.</summary>
    public async Task<IReadOnlyList<MeetingDto>> WithRoomCheckInsAsync(IReadOnlyList<MeetingDto> dtos, CancellationToken ct)
    {
        static bool Timed(MeetingDto dto) => dto.RoomId is not null && (dto.Recurrence is null || dto.OccurrenceStart is not null);
        var ids = dtos.Where(Timed).Select(d => d.Id).Distinct().ToList();
        if (ids.Count == 0)
        {
            return dtos;
        }

        var (first, last) = (dtos.Where(Timed).Min(d => d.StartAt), dtos.Where(Timed).Max(d => d.StartAt));
        var states = (await db.RoomCheckIns.AsNoTracking().Where(c => ids.Contains(c.MeetingId) && c.State != RoomCheckInState.Asked && c.StartAt >= first && c.StartAt <= last)
            .ToListAsync(ct)).ToDictionary(c => (c.MeetingId, (Guid?)c.RoomId, c.StartAt), c => c.State);
        return states.Count == 0 ? dtos : [.. dtos.Select(d => !Timed(d) || !states.TryGetValue((d.Id, d.RoomId, d.StartAt), out var state) ? d
            : state == RoomCheckInState.Released ? d with { RoomId = null, RoomName = null, RoomCheckIn = state } : d with { RoomCheckIn = state })];
    }

    public async Task<MeetingDto> DtoAsync(Meeting meeting, CancellationToken ct) => (await DtosAsync([meeting], ct))[0];

    /// <summary>Internal invitees must be active people of this organisation (the tenant filter keeps it to it), never the organiser.</summary>
    public async Task CheckInviteesAsync(IReadOnlyList<MeetingInviteeInput> invitees, Guid organizerId, CancellationToken ct)
    {
        var ids = invitees.Where(i => i.UserId is not null).Select(i => i.UserId!.Value).ToList();
        if (ids.Contains(organizerId))
        {
            throw AppException.BadRequest("meeting_invitees_invalid");
        }

        if (await db.Users.CountAsync(u => ids.Contains(u.Id) && u.Status == UserStatus.Active, ct) != ids.Count)
        {
            throw AppException.NotFound("user_not_found");
        }
    }
}

public sealed class CreateMeetingHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, IMediator mediator, TimeProvider clock,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies, BlueChat.Infrastructure.Activity.ActivityFeed activity, ExternalInvitees external,
    MeetingAgenda agenda, MeetingJoinSecrets secrets)
    : IRequestHandler<CreateMeeting, CreatedMeetingDto>
{
    public async Task<CreatedMeetingDto> Handle(CreateMeeting request, CancellationToken ct)
    {
        await BlueChat.Application.Features.People.GuestRules.RequireMemberAsync(db, currentUser, ct);
        // The organiser's meeting policy: may they schedule this kind of meeting, and the options it starts with (T-232).
        var policy = await policies.MeetingAsync(currentUser.UserId, ct);
        if (request.TeamId is not null ? !policy.AllowChannelMeetingScheduling : !policy.AllowPrivateMeetingScheduling)
        {
            throw AppException.Forbidden(request.TeamId is not null ? "channel_meeting_scheduling_disabled" : "meeting_scheduling_disabled");
        }

        // Meet now from the calendar (T-622): "whether a user can start an instant private meeting".
        if (request.Instant && request.TeamId is null && !policy.AllowPrivateMeetNow)
        {
            throw AppException.Forbidden("meet_now_disabled");
        }

        // Before anything is made: a refused agenda must not leave a channel post behind (T-991).
        MeetingAgenda.Check(request.AgendaHtml, policy);

        // People of other organisations invited by address come as themselves (T-239).
        var (startAt, endAt, recurrence) = SeriesTimes.Of(request, request.AllDay);
        request = request with { StartAt = startAt, EndAt = endAt, Recurrence = recurrence, Invitees = await external.ResolveAsync(request.Invitees, [], ct) };
        await access.CheckInviteesAsync(request.Invitees, currentUser.UserId, ct);
        var now = clock.GetUtcNow();
        var passcode = MeetingRules.NewPasscode(policy.PasscodeComplexity);
        // A channel meeting (T-142, docs/00 D49): a post in the channel announces it and its thread is the meeting's chat.
        Guid? post = null;
        if (request.TeamId is { } teamId && request.ChannelId is { } channelId)
        {
            var type = await db.Channels.AsNoTracking().Where(c => c.Id == channelId && c.TeamId == teamId).Select(c => (ChannelType?)c.Type).FirstOrDefaultAsync(ct);
            if (type == ChannelType.Private)
            {
                throw AppException.BadRequest("channel_meeting_private"); // "This feature isn't available in private channels."
            }

            // Before the post is made, which a refusal must not leave behind.
            if (request.InviteChannel)
            {
                request = request with { Invitees = await WithReadersAsync(request.Invitees, channelId, ct) };
            }

            // The post goes through the channel's own rules (who may read and post, moderation, archived team).
            post = (await mediator.Send(new Teams.CreateChannelPost(teamId, channelId, Guid.NewGuid(), request.Title.Trim(), request.Title.Trim(), null), ct)).PostId;
        }

        for (var attempt = 0; ; attempt++)
        {
            // The meeting's chat: the organiser and the people of the organisation invited (spec §9.2 "chat của cuộc họp").
            // In a channel it is the post's thread: the organiser is in it already, invitees join it as members.
            var conversationId = post ?? Guid.Empty;
            if (post is null)
            {
                // A meeting's title may be 256 characters; its chat's title holds 200 (BUG-086).
                var chatTitle = request.Title.Trim();
                var conversation = new Conversation { Type = ConversationType.Meeting, Title = chatTitle.Length > 200 ? chatTitle[..200] : chatTitle };
                db.Conversations.Add(conversation);
                conversationId = conversation.Id;
                db.ConversationMembers.Add(new ConversationMember
                {
                    ConversationId = conversation.Id, UserId = currentUser.UserId, Role = ConversationMemberRole.Owner, JoinedAt = now,
                });
            }

            var already = post is null ? []
                : await db.ConversationMembers.Where(m => m.ConversationId == conversationId).Select(m => m.UserId).ToListAsync(ct);
            var invitedIds = request.Invitees.Where(i => i.UserId is not null).Select(i => i.UserId!.Value).ToList();
            var preferences = await BlueChat.Infrastructure.Meetings.MeetingChatNotifications.PreferencesAsync(db, invitedIds, ct);
            foreach (var invitee in request.Invitees.Where(i => i.UserId is not null && !already.Contains(i.UserId!.Value)))
            {
                var member = new ConversationMember
                {
                    ConversationId = conversationId, UserId = invitee.UserId!.Value, Role = ConversationMemberRole.Member, JoinedAt = now,
                };
                if (post is null)
                {
                    BlueChat.Infrastructure.Meetings.MeetingChatNotifications.MuteNew(member, preferences.GetValueOrDefault(member.UserId)); // no answer yet (T-550, T-565)
                }

                db.ConversationMembers.Add(member);
            }

            var meeting = new Meeting
            {
                OrganizerId = currentUser.UserId,
                Title = request.Title.Trim(),
                DescriptionHtml = MeetingRules.CleanDescription(request.DescriptionHtml),
                Location = MeetingRules.CleanLocation(request.Location),
                StartAt = request.StartAt.ToUniversalTime(), // timestamptz holds UTC; the time zone is kept apart
                EndAt = request.EndAt.ToUniversalTime(),
                AllDay = request.AllDay,
                TimeZone = request.TimeZone,
                Recurrence = request.Recurrence,
                ConversationId = conversationId,
                ChannelId = request.ChannelId,
                Instant = request.Instant,
                JoinCode = MeetingRules.NewJoinCode(),
                PasscodeHash = MeetingRules.HashPasscode(passcode),
                IcsUid = $"{Guid.CreateVersion7():N}@bluechat",
                // The organisation's default sensitivity label (T-607) goes on new meetings.
                // Then the template it is scheduled with (T-608).
                // The label chosen when scheduling, unless the template locks one (T-610); a required label must be there.
                Options = await MeetingLabelRules.ChooseAsync(db, await MeetingTemplateRules.ApplyAsync(db, request.TemplateId,
                    await MeetingLabelRules.WithDefaultAsync(db, MeetingOptionsDto.FromPolicy(policy), ct), ct, policies, currentUser.UserId),
                    request.LabelId, policy.RequireMeetingLabel, ct),
            };
            // CART captions on from the start (T-797: the policy's EnabledUserOverride, or a template) get their captioner's link now;
            // none where the policy says Disabled.
            var startOptions = MeetingOptionsDto.Read(meeting.Options);
            if (startOptions.CartCaptions && policy.AllowCartCaptionsScheduling == BlueChat.Infrastructure.Policies.CartCaptionsMode.Disabled)
            {
                meeting.Options = System.Text.Json.JsonSerializer.Serialize(startOptions with { CartCaptions = false }, MeetingOptionsDto.Json);
            }
            else if (startOptions.CartCaptions)
            {
                meeting.CartToken = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            }

            var secret = secrets.Renew(meeting, passcode);
            db.Meetings.Add(meeting);
            var invitees = request.Invitees.Select(invitee => new MeetingInvitee
            {
                MeetingId = meeting.Id,
                UserId = invitee.UserId,
                Email = invitee.Email?.Trim().ToLowerInvariant(),
                Required = invitee.Required,
            }).ToList();
            db.MeetingInvitees.AddRange(invitees);
            await agenda.StartAsync(meeting, request.AgendaHtml, invitedIds, ct);
            await MeetingMails.EnqueueAsync(db, meeting, "REQUEST", invitees, now, ct);
            var invitedUsers = invitees.Where(i => i.UserId is not null).Select(i => i.UserId!.Value).Distinct().ToList();
            await activity.PrepareCalendarAsync(invitedUsers, "invites", ct);
            foreach (var userId in invitedUsers)
            {
                activity.MeetingInvite(userId, conversationId, meeting.Title);
            }

            try
            {
                await db.SaveChangesAsync(ct);
                await activity.PublishAsync(ct);
                return new CreatedMeetingDto(await access.DtoAsync(meeting, ct), passcode, secrets.Link(meeting, secret));
            }
            catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error) && attempt < 3)
            {
                // A join code already taken (one in 10^11): a new one.
                activity.Discard();
                db.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>
    /// "Send personal invites" (T-1027; Microsoft Support "Channel meetings in Microsoft Teams", read 2026-12-28): the people of this organisation
    /// who read the channel, optional unless invited by name. A channel the organiser does not read gives nobody; its post is refused next.
    /// </summary>
    private async Task<IReadOnlyList<MeetingInviteeInput>> WithReadersAsync(IReadOnlyList<MeetingInviteeInput> invitees, Guid channelId, CancellationToken ct)
    {
        var me = currentUser.UserId;
        if (await ChannelReaders.Readable(db, me).AsNoTracking().FirstOrDefaultAsync(c => c.Id == channelId, ct) is not { } channel)
        {
            return invitees;
        }

        var readers = ChannelReaders.UserIds(db, channel);
        var named = invitees.Where(i => i.UserId is not null).Select(i => i.UserId!.Value).ToHashSet();
        var others = await db.Users.Where(u => readers.Contains(u.Id) && u.Id != me && u.Status == UserStatus.Active).Select(u => u.Id).ToListAsync(ct);
        IReadOnlyList<MeetingInviteeInput> all = [.. invitees, .. others.Where(id => !named.Contains(id)).Select(id => new MeetingInviteeInput(id, null, false))];
        return all.Count <= MeetingRules.MaxInvitees ? all : throw AppException.BadRequest("meeting_channel_too_large");
    }
}

public sealed class UpdateMeetingHandler(BlueChatDbContext db, MeetingAccess access, TimeProvider clock, ExternalInvitees external,
    BlueChat.Infrastructure.Activity.ActivityFeed activity, RoomBookings bookings, WebinarRegistrations registrations, MeetingAgenda agenda) : IRequestHandler<UpdateMeeting, MeetingDto>
{
    public async Task<MeetingDto> Handle(UpdateMeeting request, CancellationToken ct)
    {
        var meeting = await access.RequireOrganizerAsync(request.MeetingId, ct);
        if (meeting.CancelledAt is not null)
        {
            throw AppException.Conflict("meeting_cancelled");
        }

        // Addresses invited before stay as they were; new addresses of people of other organisations come as themselves (T-239).
        var asAddresses = await db.MeetingInvitees.Where(i => i.MeetingId == meeting.Id && i.Email != null).Select(i => i.Email!).ToListAsync(ct);
        var (startAt, endAt, recurrence) = SeriesTimes.Of(request, request.AllDay ?? meeting.AllDay);
        request = request with { StartAt = startAt, EndAt = endAt, Recurrence = recurrence, Invitees = await external.ResolveAsync(request.Invitees, asAddresses, ct) };
        await access.CheckInviteesAsync(request.Invitees, meeting.OrganizerId, ct);
        // The agenda goes with the change or neither does (T-991): someone who saved the notes meanwhile stops it before anyone is mailed.
        await using var transaction = request.AgendaHtml is null ? null : await db.Database.BeginTransactionAsync(ct);
        var note = request.AgendaHtml is null ? null
            : await agenda.ChangeAsync(meeting, request.AgendaHtml, request.AgendaVersion,
                [.. request.Invitees.Where(i => i.UserId is not null).Select(i => i.UserId!.Value)], request.Title.Trim(), ct);
        // Stored to the microsecond: a time sent back as it came is not a move.
        var moved = (meeting.StartAt - request.StartAt).Duration() >= TimeSpan.FromMilliseconds(1)
            || (meeting.EndAt - request.EndAt).Duration() >= TimeSpan.FromMilliseconds(1);
        var reshaped = meeting.Recurrence is not null && (moved || meeting.Recurrence != request.Recurrence || meeting.TimeZone != request.TimeZone);
        meeting.Title = request.Title.Trim();
        meeting.DescriptionHtml = MeetingRules.CleanDescription(request.DescriptionHtml);
        if (request.Location is not null)
        {
            meeting.Location = MeetingRules.CleanLocation(request.Location);
        }

        meeting.StartAt = request.StartAt.ToUniversalTime();
        meeting.EndAt = request.EndAt.ToUniversalTime();
        meeting.AllDay = request.AllDay ?? meeting.AllDay;
        meeting.TimeZone = request.TimeZone;
        meeting.Recurrence = request.Recurrence;
        if (moved)
        {
            // Proposed against the time it had (T-1007).
            await foreach (var proposal in db.MeetingInvitees.Where(i => i.MeetingId == meeting.Id && i.ProposedStart != null).AsAsyncEnumerable().WithCancellation(ct))
            {
                (proposal.ProposedStart, proposal.ProposedEnd) = (null, null);
            }
        }

        if (reshaped)
        {
            await SeriesExceptions.FollowAsync(db, meeting, clock.GetUtcNow(), ct);
        }

        // Its room must still be free at the new times (T-511).
        if (meeting.RoomId is { } roomId && await db.BookableRooms.AnyAsync(r => r.Id == roomId, ct))
        {
            await RoomCheck.FreeAsync(bookings, meeting, roomId, clock.GetUtcNow(), ct);
        }

        meeting.IcsSequence++; // iTIP (RFC 5546 §2.1.4): every change the invitees' calendars must take raises SEQUENCE

        // Invitees: keep the answers of those still invited, add the new, remove the dropped.
        var current = await db.MeetingInvitees.Where(i => i.MeetingId == meeting.Id).ToListAsync(ct);
        string Key(Guid? userId, string? email) => userId?.ToString() ?? email!.Trim().ToLowerInvariant();
        var wanted = request.Invitees.ToDictionary(i => Key(i.UserId, i.Email));
        var now = clock.GetUtcNow();
        var dropped = current.Where(i => !wanted.ContainsKey(Key(i.UserId, i.Email))).ToList();
        foreach (var gone in dropped)
        {
            gone.DeletedAt = now; // rows are never hard-deleted (audit)
        }

        var invited = new List<MeetingInvitee>();
        var invitedUserIds = request.Invitees.Where(i => i.UserId is not null).Select(i => i.UserId!.Value).ToList();
        await activity.PrepareCalendarAsync(invitedUserIds, "invites", ct);
        await activity.PrepareCalendarAsync(invitedUserIds, "updates", ct);

        var chatMembers = await db.ConversationMembers.Where(m => m.ConversationId == meeting.ConversationId).Select(m => m.UserId).ToListAsync(ct);
        foreach (var (key, input) in wanted)
        {
            var existing = current.FirstOrDefault(i => Key(i.UserId, i.Email) == key);
            if (existing is not null)
            {
                existing.Required = input.Required;
                invited.Add(existing);
                if (input.WholeSeries && existing.OnlyOccurrence is not null)
                {
                    await MeetingOccurrences.InviteToAllAsync(db, meeting, existing, null, ct);
                    if (existing.UserId is { } promoted)
                    {
                        activity.MeetingInvite(promoted, meeting.ConversationId, meeting.Title);
                    }

                    continue;
                }

                if (existing.UserId is { } stillInvited)
                {
                    activity.MeetingUpdated(stillInvited, meeting.ConversationId, meeting.Title); // T-567
                }

                continue;
            }

            var added = new MeetingInvitee
            {
                MeetingId = meeting.Id, UserId = input.UserId, Email = input.Email?.Trim().ToLowerInvariant(), Required = input.Required,
            };
            db.MeetingInvitees.Add(added);
            invited.Add(added);
            if (input.UserId is { } userId && !chatMembers.Contains(userId))
            {
                db.ConversationMembers.Add(new ConversationMember
                {
                    ConversationId = meeting.ConversationId, UserId = userId, Role = ConversationMemberRole.Member, JoinedAt = now,
                });
            }

            if (input.UserId is { } invitedId)
            {
                activity.MeetingInvite(invitedId, meeting.ConversationId, meeting.Title);
            }
        }

        var chat = await db.Conversations.FirstAsync(c => c.Id == meeting.ConversationId, ct);
        chat.Title = meeting.Title;
        // The changed meeting to everyone invited now; a cancellation to those no longer invited.
        await MeetingMails.EnqueueAsync(db, meeting, "REQUEST", invited, now, ct);
        await MeetingMails.EnqueueAsync(db, meeting, "CANCEL", dropped, now, ct);
        // T-866 (Microsoft Support "Schedule a webinar in Microsoft Teams", read 2026-12-21): "Users who are registered, pending registration,
        // or waitlisted for the webinar will automatically receive an email detailing changes to the event date or time." People of the
        // organisation with a seat are invitees and have it above; others get the update with their own link; those without a seat are
        // told again where they stand, with the new time.
        // A town hall's external presenters (T-864) are told in the same way.
        if (meeting.Type is MeetingType.Webinar or MeetingType.TownHall && moved)
        {
            foreach (var registration in await db.WebinarRegistrations.Where(r => r.MeetingId == meeting.Id
                         && r.Status != RegistrationStatus.Cancelled && r.Status != RegistrationStatus.Rejected).ToListAsync(ct))
            {
                switch (registration.Status)
                {
                    case RegistrationStatus.Registered when registration.UserId is null || registration.Presenter:
                        if (!await registrations.UntoldAsync(registration, ct) && registrations.LinkOf(meeting, registration) is { } link && !registration.Email.EndsWith(WebinarRules.NoMailDomain, StringComparison.Ordinal))
                        {
                            db.MeetingMails.Add(new MeetingMail
                            {
                                MeetingId = meeting.Id, Email = registration.Email, Name = registration.Name, Method = "REQUEST", Sequence = meeting.IcsSequence,
                                NextAttemptAt = now, JoinUrl = link,
                            });
                        }

                        break;
                    case RegistrationStatus.Pending:
                        registrations.Notify(meeting, registration, MeetingMailMethods.Pending);
                        break;
                    case RegistrationStatus.Waitlisted:
                        registrations.Notify(meeting, registration, MeetingMailMethods.Waitlisted);
                        break;
                }
            }
        }

        await db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        if (note is not null)
        {
            await agenda.ChangedAsync(meeting, note, ct);
        }

        await activity.PublishAsync(ct);
        return await access.DtoAsync(meeting, ct);
    }
}

/// <summary>
/// What single occurrences had of their own when their series gets new times or a new pattern (T-946). They are known by when the rule
/// put them, so each is found again by its day: one cancelled stays cancelled and an answer to one stays, at the new time of that day;
/// so does its own title or details; one moved goes back to the series' time, as the whole series was given a new one. On a day the series no longer meets nothing is left.
/// </summary>
internal static class SeriesExceptions
{
    public static async Task FollowAsync(BlueChatDbContext db, Meeting meeting, DateTimeOffset now, CancellationToken ct)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(meeting.TimeZone);
        DateTimeOffset? SameDay(DateTimeOffset before)
        {
            if (meeting.Recurrence is null)
            {
                return null;
            }

            var day = TimeZoneInfo.ConvertTime(before, zone).Date;
            foreach (var start in Recurrence.Occurrences(meeting.StartAt, meeting.TimeZone, meeting.Recurrence, before.AddDays(-2), before.AddDays(2)))
            {
                if (TimeZoneInfo.ConvertTime(start, zone).Date == day)
                {
                    return start;
                }
            }

            return null;
        }

        foreach (var row in await db.MeetingOccurrences.Where(o => o.MeetingId == meeting.Id).ToListAsync(ct))
        {
            // Its own title and details (T-960) are that day's agenda: they stay too.
            if ((row.Cancelled || row.Title is not null || row.DescriptionHtml is not null || row.Location is not null) && SameDay(row.OriginalStart) is { } start)
            {
                (row.OriginalStart, row.StartAt, row.EndAt) = (start, start, Recurrence.EndOf(meeting, start));
            }
            else
            {
                row.DeletedAt = now;
            }
        }

        foreach (var answer in await db.MeetingOccurrenceResponses.Where(r => r.MeetingId == meeting.Id).ToListAsync(ct))
        {
            if (SameDay(answer.OriginalStart) is { } start)
            {
                answer.OriginalStart = start;
            }
            else
            {
                answer.DeletedAt = now;
            }
        }

        // Those invited to single occurrences only (T-747) keep those days'.
        foreach (var invitee in await db.MeetingInvitees.Where(i => i.MeetingId == meeting.Id && i.OnlyOccurrence != null).ToListAsync(ct))
        {
            invitee.SetSingles(invitee.Singles().Select(o => SameDay(o) ?? o));
        }

        // Those taken off single occurrences (T-1013) stay off that day's.
        foreach (var invitee in await db.MeetingInvitees.Where(i => i.MeetingId == meeting.Id && i.NotOccurrences.Count > 0).ToListAsync(ct))
        {
            invitee.NotOccurrences = [.. invitee.NotOccurrences.Select(SameDay).OfType<DateTimeOffset>()];
        }
    }
}

public sealed class GetMeetingHandler(MeetingAccess access) : IRequestHandler<GetMeeting, MeetingDto>
{
    public async Task<MeetingDto> Handle(GetMeeting request, CancellationToken ct) =>
        await access.DtoAsync(await access.RequireAsync(request.MeetingId, ct), ct);
}

public sealed class GetMyMeetingsValidator : AbstractValidator<GetMyMeetings>
{
    public GetMyMeetingsValidator() =>
        RuleFor(x => x.To).Must((x, to) => to > x.From && to - x.From <= TimeSpan.FromDays(62)).WithErrorCode("meeting_range_invalid");
}

public sealed class GetMyMeetingsHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access)
    : IRequestHandler<GetMyMeetings, IReadOnlyList<MeetingDto>>
{
    public async Task<IReadOnlyList<MeetingDto>> Handle(GetMyMeetings request, CancellationToken ct)
    {
        var me = currentUser.UserId;
        var (from, to) = (request.From.ToUniversalTime(), request.To.ToUniversalTime());
        // Single meetings that overlap the range, and recurring ones that started before its end (expanded below).
        var meetings = await db.Meetings.AsNoTracking()
            .Where(m => m.Type != MeetingType.Breakout && (m.Recurrence == null ? m.StartAt < to && m.EndAt > from : m.StartAt < to)
                && (m.OrganizerId == me || db.MeetingInvitees.Any(i => i.MeetingId == m.Id && i.UserId == me && !i.RemovedFromCalendar))
                // Nobody can open a meeting of a deleted channel or team (BUG-212); restored, it is back.
                && (m.ChannelId == null || db.Channels.Any(c => c.Id == m.ChannelId && db.Teams.Any(t => t.Id == c.TeamId))))
            .OrderBy(m => m.StartAt).ThenBy(m => m.Id).Take(500).ToListAsync(ct);
        return await ExpandAsync(db, access, meetings, from, to, ct);
    }

    /// <summary>The meetings as shown in [from, to): a recurring one once per occurrence, each moved or cancelled one as it is now.</summary>
    public static async Task<IReadOnlyList<MeetingDto>> ExpandAsync(BlueChatDbContext db, MeetingAccess access, IReadOnlyList<Meeting> meetings,
        DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var dtos = await access.DtosAsync(meetings, ct);
        var recurringIds = meetings.Where(m => m.Recurrence is not null).Select(m => m.Id).ToList();
        var exceptions = await db.MeetingOccurrences.AsNoTracking().Where(o => recurringIds.Contains(o.MeetingId)).ToListAsync(ct);
        // Answers to single occurrences (T-552) show on those occurrences: mine, and each invitee's among the people (T-961).
        var me = access.UserId;
        var answers = (await db.MeetingOccurrenceResponses.AsNoTracking().Where(r => recurringIds.Contains(r.MeetingId)).ToListAsync(ct))
            .ToDictionary(r => (r.MeetingId, r.OriginalStart, r.UserId), r => r.Response);
        // Invited to one occurrence only (T-747): just that one shows, and they are among the people of that one alone. Taken off one (T-1013): the others.
        static string Who(Guid? userId, string? email) => userId?.ToString() ?? email ?? "";
        var partly = (await db.MeetingInvitees.AsNoTracking().Where(i => recurringIds.Contains(i.MeetingId) && (i.OnlyOccurrence != null || i.NotOccurrences.Count > 0))
            .ToListAsync(ct)).ToDictionary(i => (i.MeetingId, Who(i.UserId, i.Email)));
        MeetingDto Of(MeetingDto dto, DateTimeOffset start) => dto with
        {
            MyResponse = dto.MyResponse is not null && answers.TryGetValue((dto.Id, start, me), out var own) ? own : dto.MyResponse,
            Invitees = [.. dto.Invitees.Where(i => !partly.TryGetValue((dto.Id, Who(i.UserId, i.Email)), out var row) || row.IsInvitedTo(start))
                .Select(i => i.UserId is { } id && answers.TryGetValue((dto.Id, start, id), out var answer) ? i with { Response = answer } : i)],
        };
        var occurrences = new List<MeetingDto>();
        foreach (var (meeting, dto) in meetings.Zip(dtos))
        {
            if (meeting.Recurrence is null)
            {
                occurrences.Add(dto);
                continue;
            }

            // Each occurrence in the range, as the meeting with that occurrence's times (T-141); one moved or cancelled on its
            // own shows as it is now, also when it was moved into the range from outside it.
            var changed = exceptions.Where(o => o.MeetingId == meeting.Id).ToDictionary(o => o.OriginalStart);
            var mine = meeting.OrganizerId != me ? partly.GetValueOrDefault((meeting.Id, Who(me, null))) : null;
            foreach (var start in Recurrence.Occurrences(meeting.StartAt, meeting.TimeZone, meeting.Recurrence, from - Recurrence.Reach(meeting), to))
            {
                if (changed.ContainsKey(start) || mine?.IsInvitedTo(start) == false)
                {
                    continue;
                }

                if (Recurrence.EndOf(meeting, start) is var end && end > from)
                {
                    occurrences.Add(Of(dto, start) with { StartAt = start, EndAt = end, OccurrenceStart = start });
                }
            }

            foreach (var exception in changed.Values.Where(o => o.StartAt < to && o.EndAt > from && mine?.IsInvitedTo(o.OriginalStart) != false))
            {
                occurrences.Add(MeetingOccurrences.Shown(Of(dto, exception.OriginalStart), exception) with
                {
                    Cancelled = dto.Cancelled || exception.Cancelled, OccurrenceCancelled = exception.Cancelled && !dto.Cancelled,
                });
            }
        }

        return await access.WithRoomCheckInsAsync([.. occurrences.OrderBy(o => o.StartAt).ThenBy(o => o.Id).Take(500)], ct);
    }
}

public sealed class CancelMeetingHandler(BlueChatDbContext db, MeetingAccess access, WebinarRegistrations registrations, TimeProvider clock,
    BlueChat.Infrastructure.Activity.ActivityFeed activity) : IRequestHandler<CancelMeeting, MeetingDto>
{
    public async Task<MeetingDto> Handle(CancelMeeting request, CancellationToken ct)
    {
        var meeting = await access.RequireOrganizerAsync(request.MeetingId, ct);
        if (meeting.CancelledAt is null)
        {
            meeting.CancelledAt = clock.GetUtcNow();
            meeting.IcsSequence++; // iTIP CANCEL carries a higher SEQUENCE than the last REQUEST
            var invitees = await db.MeetingInvitees.Where(i => i.MeetingId == meeting.Id).ToListAsync(ct);
            await MeetingMails.EnqueueAsync(db, meeting, "CANCEL", invitees, meeting.CancelledAt.Value, ct);
            // Those of the organisation invited are told in Activity too, as each chose (T-567).
            var people = invitees.Where(i => i.UserId is not null).Select(i => i.UserId!.Value).Distinct().ToList();
            await activity.PrepareCalendarAsync(people, "cancellations", ct);
            foreach (var userId in people)
            {
                activity.MeetingCancelled(userId, meeting.ConversationId, meeting.Title);
            }

            // A webinar's registrants from outside are not invitees: they are told too (T-186).
            foreach (var registration in await db.WebinarRegistrations.Where(r => r.MeetingId == meeting.Id && r.Status == RegistrationStatus.Registered
                         && r.UserId == null).ToListAsync(ct))
            {
                await registrations.WithdrawAsync(meeting, registration, ct);
            }

            await db.SaveChangesAsync(ct);
            await activity.PublishAsync(ct);
        }

        return await access.DtoAsync(meeting, ct);
    }
}

public sealed class RespondToMeetingValidator : AbstractValidator<RespondToMeeting>
{
    public RespondToMeetingValidator(TimeProvider clock)
    {
        RuleFor(x => x.Response).Must(r => r is MeetingResponse.Accepted or MeetingResponse.Tentative or MeetingResponse.Declined or MeetingResponse.Follow)
            .WithErrorCode("meeting_response_invalid");
        RuleFor(x => x.Note).MaximumLength(500).WithErrorCode("meeting_response_invalid");
        RuleFor(x => x.Proposal).Must(p => MeetingRules.CanPropose(p, clock.GetUtcNow())).WithErrorCode("meeting_time_invalid");
    }
}

public sealed partial class RespondToMeetingHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access,
    BlueChat.Infrastructure.Activity.ActivityFeed activity) : IRequestHandler<RespondToMeeting, MeetingDto>
{
    public async Task<MeetingDto> Handle(RespondToMeeting request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        var invitee = await db.MeetingInvitees.FirstOrDefaultAsync(i => i.MeetingId == meeting.Id && i.UserId == currentUser.UserId, ct)
            ?? throw AppException.Forbidden("meeting_not_invited");
        // Another time comes with a tentative answer or a decline (T-1007).
        if (request.Proposal is not null && (request.OccurrenceStart is not null || !MeetingRules.TakesProposals(meeting)
                || request.Response is not (MeetingResponse.Tentative or MeetingResponse.Declined)))
        {
            throw AppException.Conflict("meeting_proposal_not_allowed");
        }

        (DateTimeOffset StartAt, DateTimeOffset EndAt)? proposed = request.Proposal is { } other
            ? SeriesTimes.Of(other.StartAt, other.EndAt, meeting.TimeZone, meeting.AllDay) : null;
        // The organiser is told of a new answer, and of any answer with a note (T-549).
        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (request.Proposal is not null || request.OccurrenceStart is not null || invitee.Response != request.Response || note is not null)
        {
            activity.MeetingResponded(meeting.OrganizerId, meeting.ConversationId, meeting.Title,
                request.Proposal is null ? (int)request.Response : BlueChat.Infrastructure.Activity.ActivityFeed.ProposedAnswer, note);
        }

        if (request.OccurrenceStart is { } occurrenceStart)
        {
            if (!invitee.IsInvitedTo(occurrenceStart.ToUniversalTime()))
            {
                throw AppException.Forbidden("meeting_not_invited");
            }

            await AnswerOccurrenceAsync(meeting, occurrenceStart.ToUniversalTime(), request.Response, request.RepliedAt, ct);
            await db.SaveChangesAsync(ct);
            await activity.PublishAsync(ct);
            return await access.DtoAsync(meeting, ct);
        }

        invitee.Response = request.Response;
        invitee.RepliedAt = request.RepliedAt ?? invitee.RepliedAt;
        (invitee.ProposedStart, invitee.ProposedEnd) = (proposed?.StartAt.ToUniversalTime(), proposed?.EndAt.ToUniversalTime());
        // A new answer to the series replaces the answers to its single occurrences; a calendar reply that arrives late leaves those written after it.
        await db.MeetingOccurrenceResponses.Where(r => r.MeetingId == meeting.Id && r.UserId == currentUser.UserId
            && (request.RepliedAt == null || r.RepliedAt == null || r.RepliedAt <= request.RepliedAt)).ExecuteDeleteAsync(ct);
        await BlueChat.Infrastructure.Meetings.MeetingChatNotifications.ApplyAsync(db, meeting.ConversationId, currentUser.UserId, request.Response, ct);
        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);
        return await access.DtoAsync(meeting, ct);
    }
}

public sealed partial class RespondToMeetingHandler
{
    /// <summary>
    /// One occurrence's answer (T-552). Declining it mutes the chat, never hides it: "If you decline a single instance of a series, the
    /// chat will be muted unless you send a message or join the meeting" (Microsoft Support "Chat in Microsoft Teams meetings", read
    /// 2026-12-14).
    /// </summary>
    private async Task AnswerOccurrenceAsync(Meeting meeting, DateTimeOffset original, MeetingResponse response, DateTimeOffset? repliedAt, CancellationToken ct)
    {
        if (meeting.Recurrence is null)
        {
            throw AppException.BadRequest("meeting_not_recurring");
        }

        if (!Recurrence.Occurrences(meeting.StartAt, meeting.TimeZone, meeting.Recurrence, original.AddMinutes(-1), original.AddMinutes(1)).Any(o => o == original))
        {
            throw AppException.NotFound("occurrence_not_found");
        }

        var row = await db.MeetingOccurrenceResponses.FirstOrDefaultAsync(r => r.MeetingId == meeting.Id && r.UserId == currentUser.UserId && r.OriginalStart == original, ct);
        if (row is null)
        {
            row = new MeetingOccurrenceResponse { MeetingId = meeting.Id, UserId = currentUser.UserId, OriginalStart = original };
            db.MeetingOccurrenceResponses.Add(row);
        }

        row.Response = response;
        row.RepliedAt = repliedAt ?? row.RepliedAt;
        if (response == MeetingResponse.Declined)
        {
            await BlueChat.Infrastructure.Meetings.MeetingChatNotifications.ApplyAsync(db, meeting.ConversationId, currentUser.UserId, MeetingResponse.Tentative, ct);
        }
    }
}

/// <summary>
/// "The organizer can accept a proposal by adjusting the meeting time as appropriate" (T-1007; Microsoft Learn "Propose new meeting times",
/// read 2026-12-27): the meeting moves, everyone gets the change, every proposal goes, and who proposed has not answered the new time yet.
/// </summary>
public sealed class AcceptProposedTimeHandler(BlueChatDbContext db, MeetingAccess access, IMediator mediator) : IRequestHandler<AcceptProposedTime, MeetingDto>
{
    public async Task<MeetingDto> Handle(AcceptProposedTime request, CancellationToken ct)
    {
        var meeting = await access.RequireOrganizerAsync(request.MeetingId, ct);
        var invitees = await db.MeetingInvitees.Where(i => i.MeetingId == meeting.Id).ToListAsync(ct);
        // The time they see is the time they take: a proposal changed or withdrawn meanwhile is not.
        if (invitees.FirstOrDefault(i => request.UserId is { } id ? i.UserId == id
                : i.UserId is null && string.Equals(i.Email, request.Email, StringComparison.OrdinalIgnoreCase)) is not { ProposedStart: { } start, ProposedEnd: { } end } proposer
            || (start - request.StartAt).Duration() >= TimeSpan.FromMilliseconds(1))
        {
            throw AppException.Conflict("meeting_proposal_gone");
        }

        proposer.Response = MeetingResponse.None;
        return await mediator.Send(new UpdateMeeting(meeting.Id, meeting.Title, meeting.DescriptionHtml, start, end, meeting.TimeZone, meeting.Recurrence,
            [.. invitees.Select(i => new MeetingInviteeInput(i.UserId, i.UserId is null ? i.Email : null, i.Required))]), ct);
    }
}

/// <summary>
/// "Remove from calendar" (T-456): an invitee takes a cancelled meeting off their own calendar; the organiser's and the other
/// invitees' calendars keep it. Only a cancelled meeting: one still on is declined instead.
/// </summary>
public sealed record RemoveMeetingFromCalendar(Guid MeetingId) : IRequest;

public sealed class RemoveMeetingFromCalendarHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access)
    : IRequestHandler<RemoveMeetingFromCalendar>
{
    public async Task Handle(RemoveMeetingFromCalendar request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        var invitee = await db.MeetingInvitees.FirstOrDefaultAsync(i => i.MeetingId == meeting.Id && i.UserId == currentUser.UserId, ct)
            ?? throw AppException.Forbidden("meeting_not_invited");
        if (meeting.CancelledAt is null)
        {
            throw AppException.Conflict("meeting_not_cancelled");
        }

        invitee.RemovedFromCalendar = true;
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// Forward a meeting (T-458; Microsoft Support "Invite people to a meeting in Microsoft Teams", read 2026-12-14): "Invite someone to a meeting
/// you didn't organize by forwarding the meeting to them", with "an optional message"; they get the meeting request "that appears to come
/// from the meeting organizer" and "The meeting organizer will be notified". People of the organisation, added as optional invitees. A
/// recurring meeting goes whole, or just one occurrence of it (T-747, <paramref name="OccurrenceStart"/>: its original start), which is
/// then the only one on their calendar.
/// </summary>
public sealed record ForwardMeeting(Guid MeetingId, IReadOnlyList<Guid> UserIds, string? Note, DateTimeOffset? OccurrenceStart = null) : IRequest<MeetingDto>;

public sealed class ForwardMeetingValidator : AbstractValidator<ForwardMeeting>
{
    public ForwardMeetingValidator()
    {
        RuleFor(x => x.UserIds).NotEmpty().Must(ids => ids.Count <= 50 && ids.Distinct().Count() == ids.Count);
        RuleFor(x => x.Note).MaximumLength(500);
    }
}

public sealed class ForwardMeetingHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, TimeProvider clock,
    BlueChat.Infrastructure.Activity.ActivityFeed activity) : IRequestHandler<ForwardMeeting, MeetingDto>
{
    public async Task<MeetingDto> Handle(ForwardMeeting request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        if (!await db.MeetingInvitees.AnyAsync(i => i.MeetingId == meeting.Id && i.UserId == currentUser.UserId, ct))
        {
            throw AppException.Forbidden("meeting_not_invited"); // the organiser adds people by changing the meeting
        }

        if (meeting.CancelledAt is not null)
        {
            throw AppException.Conflict("meeting_cancelled");
        }

        if (!MeetingOptionsDto.Read(meeting.Options).AllowInviteForwarding)
        {
            throw AppException.Forbidden("meeting_invite_forwarding_off");
        }

        DateTimeOffset? only = null;
        if (request.OccurrenceStart is { } occurrence)
        {
            only = occurrence.ToUniversalTime();
            if (meeting.Recurrence is null)
            {
                throw AppException.BadRequest("meeting_not_recurring");
            }

            if (!Recurrence.Occurrences(meeting.StartAt, meeting.TimeZone, meeting.Recurrence, only.Value.AddMinutes(-1), only.Value.AddMinutes(1))
                    .Any(o => o == only.Value)
                || await db.MeetingOccurrences.AnyAsync(o => o.MeetingId == meeting.Id && o.OriginalStart == only.Value && o.Cancelled, ct))
            {
                throw AppException.NotFound("occurrence_not_found");
            }
        }

        await access.CheckInviteesAsync(request.UserIds.Select(id => new MeetingInviteeInput(id, null, false)).ToList(), meeting.OrganizerId, ct);
        var invited = await db.MeetingInvitees.Where(i => i.MeetingId == meeting.Id && i.UserId != null && request.UserIds.Contains(i.UserId.Value)).ToListAsync(ct);
        // Invited to single occurrences only, and now forwarded the series: they are invited to all of it (T-960).
        var ones = only is null ? invited.Where(i => i.OnlyOccurrence is not null).ToList() : [];
        // Taken off this occurrence (T-1013) or invited to others alone (T-1014), and now forwarded it: they are invited to it too.
        var back = only is { } again ? invited.Where(i => !i.IsInvitedTo(again)).ToList() : [];
        var already = invited.Except(ones).Except(back).Select(i => i.UserId!.Value).ToList();
        var chatMembers = await db.ConversationMembers.Where(m => m.ConversationId == meeting.ConversationId).Select(m => m.UserId).ToListAsync(ct);
        var now = clock.GetUtcNow();
        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        var added = new List<MeetingInvitee>();
        await activity.PrepareCalendarAsync(request.UserIds, "invites", ct);
        foreach (var invitee in ones)
        {
            await MeetingOccurrences.InviteToAllAsync(db, meeting, invitee, Recurrence.EndOf(meeting), ct);
            added.Add(invitee);
            activity.MeetingInvite(invitee.UserId!.Value, meeting.ConversationId, meeting.Title, note);
        }

        foreach (var userId in request.UserIds.Where(id => invited.All(i => i.UserId != id)))
        {
            var invitee = new MeetingInvitee { MeetingId = meeting.Id, UserId = userId, Required = false, OnlyOccurrence = only };
            db.MeetingInvitees.Add(invitee);
            added.Add(invitee);
            if (!chatMembers.Contains(userId))
            {
                // One occurrence: the chat is theirs until it ends (as moved, if it was).
                await MeetingOccurrences.AddToChatAsync(db, meeting, userId, only is { } one
                    ? (await db.MeetingOccurrences.AsNoTracking().Where(o => o.MeetingId == meeting.Id && o.OriginalStart == one)
                        .Select(o => (DateTimeOffset?)o.EndAt).FirstOrDefaultAsync(ct)) ?? Recurrence.EndOf(meeting, one)
                    : Recurrence.EndOf(meeting), now, ct);
            }

            activity.MeetingInvite(userId, meeting.ConversationId, meeting.Title, note);
        }

        foreach (var invitee in back)
        {
            invitee.Include(only!.Value);
            await MeetingOccurrences.KeepChatAsync(db, meeting, invitee, now, ct, invited: true);
            activity.MeetingInvite(invitee.UserId!.Value, meeting.ConversationId, meeting.Title, note);
        }

        if (added.Count + back.Count > 0)
        {
            var names = await db.Users.Where(u => request.UserIds.Contains(u.Id) && !already.Contains(u.Id)).Select(u => u.DisplayName).ToListAsync(ct);
            await activity.PrepareCalendarAsync([meeting.OrganizerId], "forwarded", ct);
            activity.MeetingForwarded(meeting.OrganizerId, meeting.ConversationId, meeting.Title, string.Join(", ", names.Order()));
            await MeetingMails.EnqueueAsync(db, meeting, "REQUEST", added, now, ct);
            await MeetingMails.EnqueueAsync(db, meeting, "REQUEST", back, now, ct, only);
        }

        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);
        return await access.DtoAsync(meeting, ct);
    }
}

/// <summary>What someone holding a meeting's join code sees before joining (T-147).</summary>
/// <param name="PeopleIn">"Show meeting info on join screen" (T-604): how many are in the meeting now; null when the option is off.</param>
/// <param name="OrganizerIn">With the same option: whether the organiser is in the meeting yet.</param>
public sealed record MeetingLobbyDto(Guid Id, string Title, DateTimeOffset StartAt, DateTimeOffset EndAt, string TimeZone, string OrganizerName,
    bool Cancelled, bool NeedsPasscode, Guid? ConversationId, int? PeopleIn = null, bool? OrganizerIn = null,
    // Its link no longer works (T-897).
    bool Expired = false,
    // It lasts whole days (T-1008).
    bool AllDay = false);

public sealed record GetMeetingByCode(string Code) : IRequest<MeetingLobbyDto>;

/// <summary>Joins a meeting by its code: invitees and its chat's members at once, others of the organisation with the passcode or the secret of its
/// link (T-1000).</summary>
public sealed record JoinMeetingByCode(string Code, string? Passcode, string? LinkSecret = null) : IRequest<MeetingDto>;

/// <summary>
/// Whether an ID and a passcode let me in, for "Join with an ID" (T-999): nobody is joined yet. An ID nobody has, one of another organisation and
/// a wrong passcode are one and the same answer, at the same cost of hashing. Someone already in the meeting needs no passcode.
/// </summary>
public sealed record CheckMeetingCode(string Code, string? Passcode) : IRequest<bool>;

public sealed class CheckMeetingCodeHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingCodes codes, BlueChat.Infrastructure.Calls.GuestJoinLimit limit)
    : IRequestHandler<CheckMeetingCode, bool>
{
    public async Task<bool> Handle(CheckMeetingCode request, CancellationToken ct)
    {
        var digits = MeetingCodes.Normalize(request.Code);
        var meeting = digits.Length == 12 ? await db.Meetings.AsNoTracking().FirstOrDefaultAsync(m => m.JoinCode == digits, ct) : null;
        if (meeting is not null && await codes.IsInsiderAsync(meeting, ct))
        {
            return true;
        }

        // The same limit per person as joining (BUG-338), so that asking here first is no way round it.
        var guesser = $"user:{currentUser.UserId:N}";
        if (!await limit.MayTryAsync(guesser, null))
        {
            throw new AppException(429, "rate_limited");
        }

        var passcode = (request.Passcode ?? "").Trim();
        var matches = MeetingRules.PasscodeMatches(passcode.Length <= 32 ? passcode : "", meeting?.PasscodeHash ?? MeetingRules.UnknownPasscodeHash);
        if (meeting is not null && (matches || meeting.Type == MeetingType.TownHall))
        {
            return true;
        }

        await limit.FailedAsync(guesser, null);
        throw AppException.NotFound("meeting_not_found");
    }
}

public sealed class MeetingCodes(BlueChatDbContext db, ICurrentUser currentUser)
{
    public static string Normalize(string code) => new(code.Where(char.IsAsciiDigit).ToArray());

    /// <summary>The meeting with this code in my organisation (a code from another organisation reads as unknown).</summary>
    public async Task<Meeting> FindAsync(string code, CancellationToken ct)
    {
        var digits = Normalize(code);
        return digits.Length == 12
            ? await db.Meetings.FirstOrDefaultAsync(m => m.JoinCode == digits, ct) ?? throw AppException.NotFound("meeting_not_found")
            : throw AppException.NotFound("meeting_not_found");
    }

    public async Task<bool> IsInsiderAsync(Meeting meeting, CancellationToken ct)
    {
        var me = currentUser.UserId;
        return meeting.OrganizerId == me
            || await db.MeetingInvitees.AnyAsync(i => i.MeetingId == meeting.Id && i.UserId == me, ct)
            || await db.ConversationMembers.AnyAsync(m => m.ConversationId == meeting.ConversationId && m.UserId == me && m.LeftAt == null, ct);
    }
}

public sealed class GetMeetingByCodeHandler(BlueChatDbContext db, MeetingCodes codes, ICurrentUser currentUser, MeetingRooms rooms, TimeProvider clock,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies) : IRequestHandler<GetMeetingByCode, MeetingLobbyDto>
{
    public async Task<MeetingLobbyDto> Handle(GetMeetingByCode request, CancellationToken ct)
    {
        var meeting = await codes.FindAsync(request.Code, ct);
        var insider = await codes.IsInsiderAsync(meeting, ct);
        var organizer = await db.Users.Where(u => u.Id == meeting.OrganizerId).Select(u => u.DisplayName).FirstOrDefaultAsync(ct) ?? "";
        // "Show meeting info on join screen" (T-604): how many are in and whether the organiser is, before joining.
        int? peopleIn = null;
        bool? organizerIn = null;
        // Who sees it is the organiser's meeting policy's (T-618): those who bypass the lobby, everyone, or nobody.
        var options = MeetingOptionsDto.Read(meeting.Options);
        var shown = options.ShowJoinInfo && (await policies.MeetingAsync(meeting.OrganizerId, ct)).AllowedUsersForMeetingDetails switch
        {
            BlueChat.Infrastructure.Policies.MeetingDetailsUsers.None => false,
            BlueChat.Infrastructure.Policies.MeetingDetailsUsers.Everyone => true,
            _ => await rooms.BypassesLobbyAsync(meeting, options, currentUser.UserId, ct),
        };
        if (shown)
        {
            var inRoom = await db.Calls.Where(c => c.ConversationId == meeting.ConversationId && c.State != CallState.Ended)
                .SelectMany(c => db.CallParticipants.Where(p => p.CallId == c.Id && p.Response == CallResponse.Joined).Select(p => p.UserId)).ToListAsync(ct);
            peopleIn = inRoom.Count;
            organizerIn = inRoom.Contains(meeting.OrganizerId);
        }

        return new MeetingLobbyDto(meeting.Id, meeting.Title, meeting.StartAt, meeting.EndAt, meeting.TimeZone, organizer, meeting.CancelledAt is not null,
            !insider && meeting.Type != MeetingType.TownHall, insider ? meeting.ConversationId : null, peopleIn, organizerIn,
            await MeetingExpiry.IsExpiredAsync(db, meeting, clock.GetUtcNow(), ct), meeting.AllDay);
    }
}

public sealed class JoinMeetingByCodeHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingCodes codes, MeetingAccess access, TimeProvider clock,
    BlueChat.Infrastructure.Calls.GuestJoinLimit limit) : IRequestHandler<JoinMeetingByCode, MeetingDto>
{
    public async Task<MeetingDto> Handle(JoinMeetingByCode request, CancellationToken ct)
    {
        var meeting = await codes.FindAsync(request.Code, ct);
        if (meeting.CancelledAt is not null)
        {
            throw AppException.Conflict("meeting_cancelled");
        }

        await MeetingExpiry.RequireAsync(db, meeting, clock.GetUtcNow(), ct);
        if (!await codes.IsInsiderAsync(meeting, ct))
        {
            // A town hall's link is its way in (T-189): an audience event, no passcode.
            if (meeting.Type != MeetingType.TownHall)
            {
                // Guessing is limited per person, as it is per address for people without an account (BUG-338).
                var guesser = $"user:{currentUser.UserId:N}";
                if (!await limit.MayTryAsync(guesser, null))
                {
                    throw new AppException(429, "rate_limited");
                }

                if (!(request.LinkSecret is { Length: > 0 and <= 64 } secret ? MeetingJoinSecrets.Matches(meeting, secret)
                    : request.Passcode is { Length: > 0 and <= 32 } passcode && MeetingRules.PasscodeMatches(passcode.Trim(), meeting.PasscodeHash)))
                {
                    await limit.FailedAsync(guesser, null);
                    throw AppException.Forbidden("meeting_passcode_wrong");
                }
            }

            // In with the passcode: a member of the meeting's chat from now on (its call is the meeting room). A town hall's
            // audience is in it only to reach the call: no history, no chat, nobody else's name (BUG-079).
            var audience = meeting.Type is MeetingType.TownHall or MeetingType.Webinar
                && MeetingRooms.RoleOf(meeting, MeetingOptionsDto.Read(meeting.Options), currentUser.UserId) == CallRole.Attendee;
            db.ConversationMembers.Add(new ConversationMember
            {
                ConversationId = meeting.ConversationId, UserId = currentUser.UserId, JoinedAt = clock.GetUtcNow(),
                Role = audience ? ConversationMemberRole.Audience : ConversationMemberRole.Member, HistoryToSequence = audience ? 0 : null,
            });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error))
            {
                db.ChangeTracker.Clear(); // joined twice at once
            }
        }

        return await access.DtoAsync(meeting, ct);
    }
}

/// <summary>
/// Who lets people in from the lobby (T-368; Microsoft Support "Meeting options in Microsoft Teams", read 2026-12-14: "Who can admit from
/// the lobby", "By default, organizers, co-organizers, and presenters can admit people from the lobby").
/// </summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<LobbyAdmitters>))]
public enum LobbyAdmitters
{
    OrganizersAndPresenters,
    Organizers,
}

/// <summary>
/// Who may start the meeting's recording (T-371; Microsoft Support "Meeting options in Microsoft Teams", read 2026-12-14: "Who can record
/// and transcribe": "organizers and co-organizers; organizers, co-organizers, and presenters; or no one"). Those who run the meeting can
/// always stop one that is running.
/// </summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<MeetingRecorders>))]
public enum MeetingRecorders
{
    OrganizersAndPresenters,
    Organizers,
    NoOne,
}

/// <summary>
/// Who watches the meeting's recordings (T-372; Microsoft Support "Meeting options in Microsoft Teams", read 2026-12-14: "Who has access to
/// the recording and transcript": "everyone, organizers and co-organizers, or specific people"). Everyone means the meeting's people, as
/// before; the organisers always watch.
/// </summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<RecordingAccess>))]
public enum RecordingAccess
{
    Everyone,
    Organizers,
    Specific,
}

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<LobbyBypass>))]
public enum LobbyBypass
{
    Organizers,
    Invited,
    Organization,
    Everyone,
}

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<Presenters>))]
public enum Presenters
{
    Organizers,
    Specific,
    Organization,
    Everyone,
}

/// <summary>Who controls a town hall's production tools (T-334; Microsoft Support "Control town hall production tools in Microsoft
/// Teams", read 2026-12-13: "Organizer and co-organizers", "Organizer, co-organizers, and presenters", "Specific people").</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<ProductionControl>))]
public enum ProductionControl
{
    Organizers,
    Presenters,
    Specific,
}

/// <summary>"Manage what attendees see" in a town hall (T-334; Microsoft Support "Manage what attendees see in Microsoft Teams", read
/// 2026-12-13): Off, On (the default: changes go live at once) or On with preview (producers queue changes, then send them live).</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<AttendeeView>))]
public enum AttendeeView
{
    On,
    Off,
    Preview,
}

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<MeetingChat>))]
public enum MeetingChat
{
    On,
    Off,
    InMeetingOnly,
}

/// <summary>
/// Meeting options (spec §9.2, T-148), as Teams offers them (support.microsoft.com "Using the lobby in Microsoft Teams
/// meetings", learn.microsoft.com "Configure Teams meetings with … protection", read 2026-11-30): who goes straight in, who
/// presents, attendees' mic and camera, the chat, reactions, recording, locking, hiding names, forwarding the invitation.
/// Kept as JSON on the meeting; defaults follow Teams' (people in the organisation bypass the lobby, everyone presents).
/// </summary>
public sealed record MeetingOptionsDto
{
    public LobbyBypass LobbyBypass { get; init; } = LobbyBypass.Organization;

    public LobbyAdmitters LobbyAdmitters { get; init; } = LobbyAdmitters.OrganizersAndPresenters;

    /// <summary>Nobody waits in the lobby: whoever cannot bypass it is turned away at once (T-370; Microsoft Support "Meeting options in
    /// Microsoft Teams", read 2026-12-14: "Reject anyone who can't bypass the lobby"). A town hall's attendees still wait for it to start.</summary>
    public bool RejectLobby { get; init; }

    /// <summary>A webinar's registrants coming with their own link go straight in (T-651; Microsoft Support "Manage webinar registration in
    /// Microsoft Teams", read 2026-12-15: "Attendees with a registration link can bypass the lobby"). Webinars only.</summary>
    public bool RegistrantsBypassLobby { get; init; }

    public Presenters Presenters { get; init; } = Presenters.Everyone;

    /// <summary>With <see cref="Presenters.Specific"/>: the people of the organisation who may present.</summary>
    public IReadOnlyList<Guid> PresenterIds { get; init; } = [];

    /// <summary>"Allow attendees to discover the event" (T-1042; Microsoft Support "Publicize an event in the Microsoft Teams Events app", read
    /// 2026-12-31): the organisation finds this webinar or town hall in the Events app's Discover tab. Null, for events scheduled before there
    /// was the choice: a published webinar is shown, a town hall is not, whose organisers shared the link with whom they wanted.</summary>
    public bool? Discoverable { get; init; }

    public bool AttendeeMic { get; init; } = true;

    public bool AttendeeCamera { get; init; } = true;

    public MeetingChat Chat { get; init; } = MeetingChat.On;

    public bool Reactions { get; init; } = true;

    /// <summary>"Allow raise hands" (T-704): off, attendees can't raise a hand; organisers and presenters still can.</summary>
    public bool RaiseHands { get; init; } = true;

    /// <summary>Two people may share their screens at the same time (T-959; mc.merill.net MC1528014, updated 2026-12-08, read 2026-12-25: "Meeting
    /// organizers will also have a meeting option to control whether multiple presenters can share simultaneously in an individual
    /// meeting", on by default). Off, a screen started ends the one shared before.</summary>
    public bool SimultaneousSharing { get; init; } = true;

    public bool RecordAutomatically { get; init; }

    public MeetingRecorders Recorders { get; init; } = MeetingRecorders.OrganizersAndPresenters;

    public RecordingAccess RecordingAccess { get; init; } = RecordingAccess.Everyone;

    /// <summary>With <see cref="RecordingAccess.Specific"/>: who besides the organisers watches the recordings, at most 100.</summary>
    public IReadOnlyList<Guid> RecordingViewerIds { get; init; } = [];

    public bool Locked { get; init; }

    public bool HideAttendeeNames { get; init; }

    /// <summary>"Prevent screen captures" (T-592; Microsoft Support "Prevent screen captures in Microsoft Teams meetings", read 2026-12-15: "turned off by default"; "available for private, scheduled
    /// meetings"): the BlueChat Windows app keeps the meeting window out of screenshots; other apps join with voices only.</summary>
    public bool PreventScreenCapture { get; init; }

    /// <summary>"End-to-end encryption" (T-791; learn.microsoft.com "Manage end-to-end encryption for Microsoft Teams meetings and one-to-one
    /// calls", updated 2026-10-06): off by default; on, the meeting's media is encrypted by those in it with a key the node never has. "A maximum
    /// of 200 participants"; recording, real-time text, breakout rooms and companion mode / large gallery are not available; people joining
    /// from a platform that cannot ("Web" for Teams; here, anonymous guests) are blocked.</summary>
    public bool EndToEndEncryption { get; init; }

    /// <summary>"Provide CART captions" (T-793; Microsoft Support "Use CART captions in a Microsoft Teams meeting (human generated captions)",
    /// read 2026-12-20): a CART captioner "listens to the speech and instantaneously translates all speech to text"; the organiser copies the
    /// link and sends it to the captioner "to enter into their captioning software"; people in the meeting see the captions once they turn
    /// captions on.</summary>
    public bool CartCaptions { get; init; }

    /// <summary>"A maximum of 200 participants can attend an end-to-end encrypted meeting."</summary>
    public const int EndToEndMaxPeople = 200;

    public bool AllowForwarding { get; init; } = true;

    /// <summary>"Turn off copying and forwarding of meeting chat and transcripts" (T-595; Microsoft Support "Meeting options in Microsoft Teams", read 2026-12-15: right-click to copy,
    /// Ctrl + C, "Forward message", "Share to Outlook" and "Copy link" are not available; "This doesn't prevent screen capture or third-party
    /// software"). Off by default; on, forwarding is refused whatever <see cref="AllowForwarding"/> says.</summary>
    public bool PreventCopying { get; init; }

    /// <summary>"Apply a watermark to shared content" (T-596; Microsoft Learn "Require a watermark for sensitive Teams meetings", updated 2026-07-09, read 2026-12-15): the watermark "displays the email address" of
    /// each participant, everyone seeing their own; "Users joining meetings from unsupported platforms have an audio-only experience",
    /// anonymous participants among them.</summary>
    public bool WatermarkSharedContent { get; init; }

    /// <summary>"Apply a watermark to everyone's video feed" (T-596), the same for the video of everyone in the meeting.</summary>
    public bool WatermarkVideo { get; init; }

    /// <summary>"Enable language interpretation" (T-597; Microsoft Support "Use language interpretation in Microsoft Teams meetings", read 2026-12-15): interpreters among the invitees, each with the language
    /// spoken and the language they interpret into; attendees choose to hear the meeting in one of those, or the original audio.</summary>
    public bool Interpretation { get; init; }

    /// <summary>With <see cref="Interpretation"/>: who interprets from which language into which, at most 16 language pairs.</summary>
    public IReadOnlyList<MeetingInterpreter> Interpreters { get; init; } = [];

    /// <summary>"Enable Green room" (T-600; Microsoft Support "Using the green room in Microsoft Teams", read 2026-12-15): "only presenters or organizers can start the meeting";
    /// attendees wait until then. "Who can present" must be specific people or only organisers.</summary>
    public bool GreenRoom { get; init; }

    /// <summary>"Manage what attendees see" in a scheduled meeting (T-601; Microsoft Support "Manage what attendees see in Microsoft Teams",
    /// read 2026-12-15): with "Who can present" set to specific people; attendees "won't have camera and mic access" and see only who and
    /// what the organisers bring on screen. Town halls use <see cref="AttendeeView"/>.</summary>
    public bool ManageAttendeeView { get; init; }

    /// <summary>"Show meeting info on join screen" (T-604; Microsoft Support "Meeting options in Microsoft Teams", read 2026-12-15): before
    /// joining, people see how many are in the meeting and whether the organiser is.</summary>
    public bool ShowJoinInfo { get; init; }

    /// <summary>"Require unverified participants to verify their info before joining" (T-605; Microsoft Support "Meeting options in Microsoft Teams", read 2026-12-15): guests by link
    /// get a one-time code by mail and enter it before they wait in the lobby.</summary>
    public bool VerifyGuests { get; init; }

    /// <summary>"Meeting theme" (T-606; Microsoft Support "Use meeting themes in Microsoft Teams", read 2026-12-15): the organisation's theme
    /// applies "by default"; the organiser turns it off or picks another under "Applied meeting theme" (<see cref="ThemeId"/>, null: the first).</summary>
    public bool Theme { get; init; } = true;

    /// <summary>The meeting's sensitivity label (T-607): the options it sets cannot be changed while it is on.</summary>
    public Guid? LabelId { get; init; }

    /// <summary>The template the meeting was scheduled with (T-608): the options it locks cannot be changed.</summary>
    public Guid? TemplateId { get; init; }

    public Guid? ThemeId { get; init; }

    /// <summary>Invitees may forward the meeting to others (T-458; Microsoft Support "Invite people to a meeting in Microsoft Teams", read
    /// 2026-12-14: "If the organizer turned off Allow forwarding in Response options, you won't be able to forward the meeting or series").
    /// Separate from <see cref="AllowForwarding"/>, which is about the meeting chat's messages.</summary>
    public bool AllowInviteForwarding { get; init; } = true;

    /// <summary>Invitees may propose another time (T-1007; Microsoft Graph "event resource type", read 2026-12-27: allowNewTimeProposals,
    /// "true if the meeting organizer allows invitees to propose a new time when responding"; "The default is true").</summary>
    public bool AllowTimeProposals { get; init; } = true;

    /// <summary>The organisers get an attendance report (T-369; Microsoft Support "Meeting options in Microsoft Teams", read 2026-12-14:
    /// "Allow attendance report"). Off, the report is not offered; who was in is still recorded, so turning it on again shows it.</summary>
    public bool AttendanceReport { get; init; } = true;

    /// <summary>Q&amp;A questions wait for the organiser before others see them (T-172).</summary>
    public bool QaModerated { get; init; }

    /// <summary>People may ask a Q&amp;A question anonymously (T-172, "Anonymous posts"). Turning it off later leaves earlier anonymous
    /// questions anonymous.</summary>
    public bool QaAnonymousPosts { get; init; }

    /// <summary>People may reply to a Q&amp;A question anonymously (T-1021, "Anonymous comments"); earlier ones stay anonymous when it is turned off.</summary>
    public bool QaAnonymousComments { get; init; }

    /// <summary>Presenters manage the Q&amp;A too (Learn "Manage Q&amp;A for Teams meetings": organisers "can allow presenters to manage
    /// the Q&amp;A sessions").</summary>
    public bool QaPresentersManage { get; init; }

    /// <summary>The organiser took the Q&amp;A away (Learn "Manage Q&amp;A for Teams meetings", read 2026-12-07: organizers "can remove Q&amp;A
    /// from meetings where it was previously added to prevent attendees from using the feature"; removing it "doesn't delete the meeting
    /// data"). Those who manage the Q&amp;A still see it; turned on again, everything is back.</summary>
    public bool QaOff { get; init; }

    /// <summary>Only those who manage the Q&amp;A reply to questions (T-656; Microsoft Support "Host a town hall in Microsoft Teams", read
    /// 2026-12-15: "To prevent attendees from replying to posted questions, turn off the Replies toggle"). Earlier replies stay.</summary>
    public bool QaRepliesOff { get; init; }

    /// <summary>Only those who manage the Q&amp;A post questions (T-657; Microsoft Support "Host a town hall in Microsoft Teams", read
    /// 2026-12-15: "To prevent attendees from posting questions, turn off the Questions toggle"). People still read, vote and reply.</summary>
    public bool QaQuestionsOff { get; init; }

    /// <summary>Only those who manage the Q&amp;A vote and react (T-874; Microsoft Support "Manage upcoming events in the Microsoft Teams
    /// Events app", read 2026-12-21: Q&amp;A settings "Choose whether they can create posts, comment, upvote and react"). Earlier votes and
    /// reactions stay and still count.</summary>
    public bool QaVotesOff { get; init; }

    /// <summary>"Let people edit their display name" (T-664; Microsoft Tech Community "Edit your display name in Teams meetings", updated 2025-03-19, read 2026-12-15): off by default, and only where the organiser's meeting policy has
    /// ParticipantNameChange.</summary>
    public bool LetPeopleEditName { get; init; }

    /// <summary>Co-organisers (T-152): invitees of the organisation who run the meeting with the organiser, at most 10.</summary>
    public IReadOnlyList<Guid> CoOrganizerIds { get; init; } = [];

    /// <summary>Who controls a town hall's production tools — starts and ends it (T-334; Microsoft Support "What's new in Microsoft Teams",
    /// August-September 2026, read 2026-12-13: "Designate who can start and end an event and manage what attendees see"). Teams states no
    /// default; BlueChat keeps it with the organisers.</summary>
    public ProductionControl ProductionControl { get; init; } = ProductionControl.Organizers;

    /// <summary>How producers manage what a town hall's attendees see (T-334).</summary>
    public AttendeeView AttendeeView { get; init; } = AttendeeView.On;

    /// <summary>A town hall's attendee chat (T-647): organisers "can turn on Meeting chat in their Meeting options to allow attendees to send
    /// and view chat messages", where their events policy lets them; off until they do. Town halls only.</summary>
    public bool AttendeeChat { get; init; }

    /// <summary>With <see cref="ProductionControl.Specific"/>: people of the town hall (presenters or invitees) who control it, at most 10.</summary>
    public IReadOnlyList<Guid> ProducerIds { get; init; } = [];

    public static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    /// <summary>A new meeting's options as the organiser's meeting policy sets them (T-232, docs/00 D81).</summary>
    public static string FromPolicy(BlueChat.Infrastructure.Policies.MeetingPolicySettings policy) =>
        System.Text.Json.JsonSerializer.Serialize(new MeetingOptionsDto
        {
            LobbyBypass = policy.AutoAdmittedUsers switch
            {
                BlueChat.Infrastructure.Policies.AutoAdmittedUsers.OrganizerOnly => LobbyBypass.Organizers,
                BlueChat.Infrastructure.Policies.AutoAdmittedUsers.InvitedUsers => LobbyBypass.Invited,
                BlueChat.Infrastructure.Policies.AutoAdmittedUsers.Everyone => LobbyBypass.Everyone,
                _ => LobbyBypass.Organization,
            },
            Presenters = policy.DesignatedPresenterRoleMode switch
            {
                BlueChat.Infrastructure.Policies.PresenterRoleMode.OrganizerOnlyUserOverride => Presenters.Organizers,
                BlueChat.Infrastructure.Policies.PresenterRoleMode.EveryoneInCompanyUserOverride => Presenters.Organization,
                _ => Presenters.Everyone,
            },
            Reactions = policy.AllowMeetingReactions,
            AttendanceReport = policy.AllowEngagementReport != BlueChat.Infrastructure.Policies.EngagementReportMode.Disabled,
            QaOff = policy.QnAEngagementMode == BlueChat.Infrastructure.Policies.QnAEngagementMode.Disabled,
            Recorders = RecordersOf(policy),
            LobbyAdmitters = policy.UsersCanAdmitFromLobby == BlueChat.Infrastructure.Policies.LobbyAdmitPolicy.OrganizersOnly
                ? LobbyAdmitters.Organizers : LobbyAdmitters.OrganizersAndPresenters,
            CartCaptions = policy.AllowCartCaptionsScheduling == BlueChat.Infrastructure.Policies.CartCaptionsMode.EnabledUserOverride, // T-797
        }, Json);

    /// <summary>Who records by default, as the organiser's meeting policy says (T-625).</summary>
    public static MeetingRecorders RecordersOf(BlueChat.Infrastructure.Policies.MeetingPolicySettings policy) =>
        policy.WhoCanRecordAndTranscribeDefaultOption == BlueChat.Infrastructure.Policies.WhoCanRecord.OrganizersAndCoOrganizersOnly
            ? MeetingRecorders.Organizers : MeetingRecorders.OrganizersAndPresenters;

    /// <summary>Whether the meeting has attendance reports: its option, unless the organiser's meeting policy decides (T-617), or for a
    /// webinar or town hall the organiser's events policy (T-646).</summary>
    public static async Task<bool> AttendanceReportAsync(BlueChat.Infrastructure.Policies.IPolicyResolver policies, Meeting meeting, CancellationToken ct) =>
        (await ReportRuleAsync(policies, meeting, ct)).Forced ?? Read(meeting.Options).AttendanceReport;

    /// <summary>The organiser's policy on attendance reports for this meeting: whether it fixes them on or off, and their default.</summary>
    public static async Task<(bool? Forced, bool Default)> ReportRuleAsync(BlueChat.Infrastructure.Policies.IPolicyResolver policies, Meeting meeting,
        CancellationToken ct)
    {
        if (meeting.Type is MeetingType.Webinar or MeetingType.TownHall)
        {
            return (await policies.EventsAsync(meeting.OrganizerId, ct)).AllowEngagementReport switch
            {
                BlueChat.Infrastructure.Policies.EventEngagementReport.Disabled => (null, false),
                BlueChat.Infrastructure.Policies.EventEngagementReport.ForceEnabled => (true, true),
                BlueChat.Infrastructure.Policies.EventEngagementReport.ForceDisabled => (false, false),
                _ => (null, true),
            };
        }

        return (await policies.MeetingAsync(meeting.OrganizerId, ct)).AllowEngagementReport switch
        {
            BlueChat.Infrastructure.Policies.EngagementReportMode.Disabled => (false, false),
            BlueChat.Infrastructure.Policies.EngagementReportMode.ForceEnabled => (true, true),
            _ => (null, true),
        };
    }

    public static MeetingOptionsDto Read(string json) =>
        string.IsNullOrWhiteSpace(json) || json == "{}" ? new() : System.Text.Json.JsonSerializer.Deserialize<MeetingOptionsDto>(json, Json) ?? new();
}

/// <summary>
/// Who runs a meeting (T-152): its organiser and the co-organisers in its options. They let people in, moderate, end the
/// meeting, change its options, read attendance and moderate Q&amp;A; only the organiser changes the meeting itself (title,
/// time, invitees) and the list of co-organisers.
/// </summary>
public static class Organizers
{
    public const int MaxCoOrganizers = 10;

    public static bool Includes(Meeting meeting, Guid userId) =>
        meeting.OrganizerId == userId || MeetingOptionsDto.Read(meeting.Options).CoOrganizerIds.Contains(userId);

    /// <summary>Watches the meeting's recordings, as its options say (T-372).</summary>
    public static bool WatchesRecordings(Meeting meeting, Guid userId)
    {
        var options = MeetingOptionsDto.Read(meeting.Options);
        return options.RecordingAccess switch
        {
            RecordingAccess.Organizers => Includes(meeting, userId),
            RecordingAccess.Specific => Includes(meeting, userId) || options.RecordingViewerIds.Contains(userId),
            _ => true,
        };
    }

    /// <summary>Starts and ends a town hall: its organisers and its producers (T-334).</summary>
    public static bool Produces(Meeting meeting, Guid userId)
    {
        if (Includes(meeting, userId))
        {
            return true;
        }

        var options = MeetingOptionsDto.Read(meeting.Options);
        return meeting.Type == MeetingType.TownHall && options.ProductionControl switch
        {
            ProductionControl.Presenters => options.PresenterIds.Contains(userId),
            ProductionControl.Specific => options.ProducerIds.Contains(userId),
            _ => false,
        };
    }
}

public sealed record GetMeetingOptions(Guid MeetingId) : IRequest<MeetingOptionsDto>;

/// <summary>An interpreter of a meeting (T-597): an invitee who hears <c>From</c> and speaks <c>To</c> (language tags such as "en", "vi",
/// "pt-BR").</summary>
public sealed record MeetingInterpreter(Guid UserId, string From, string To);

public static class Interpretation
{
    /// <summary>"Up to 16 language pairs" (French to Spanish counts as one pair), "with as many interpreters as needed per pair".</summary>
    public const int MaxPairs = 16;

    private static readonly System.Text.RegularExpressions.Regex Tag = new("^[a-z]{2,3}(-[A-Z]{2})?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public static bool IsLanguage(string? tag) => tag is not null && Tag.IsMatch(tag);

    public static bool Valid(IReadOnlyList<MeetingInterpreter>? interpreters) => interpreters is not null && interpreters.Count <= 100
        && interpreters.All(i => IsLanguage(i.From) && IsLanguage(i.To) && i.From != i.To)
        && interpreters.Select(i => (i.UserId, i.From, i.To)).Distinct().Count() == interpreters.Count
        && interpreters.Select(i => (i.From, i.To)).Distinct().Count() <= MaxPairs;
}

public sealed record UpdateMeetingOptions(Guid MeetingId, MeetingOptionsDto Options) : IRequest<MeetingOptionsDto>;

public sealed class UpdateMeetingOptionsValidator : AbstractValidator<UpdateMeetingOptions>
{
    public UpdateMeetingOptionsValidator()
    {
        RuleFor(x => x.Options).NotNull();
        RuleFor(x => x.Options.LobbyBypass).IsInEnum().WithErrorCode("meeting_options_invalid");
        RuleFor(x => x.Options.LobbyAdmitters).IsInEnum().WithErrorCode("meeting_options_invalid");
        RuleFor(x => x.Options.Recorders).IsInEnum().WithErrorCode("meeting_options_invalid");
        RuleFor(x => x.Options.RecordingAccess).IsInEnum().WithErrorCode("meeting_options_invalid");
        RuleFor(x => x.Options.RecordingViewerIds).NotNull().Must(ids => ids is not null && ids.Count <= 100 && ids.Distinct().Count() == ids.Count)
            .WithErrorCode("meeting_options_invalid");
        RuleFor(x => x.Options.Presenters).IsInEnum().WithErrorCode("meeting_options_invalid");
        RuleFor(x => x.Options.Chat).IsInEnum().WithErrorCode("meeting_options_invalid");
        RuleFor(x => x.Options.ProductionControl).IsInEnum().WithErrorCode("meeting_options_invalid");
        RuleFor(x => x.Options.AttendeeView).IsInEnum().WithErrorCode("meeting_options_invalid");
        RuleFor(x => x.Options.PresenterIds).NotNull().Must(ids => ids is not null && ids.Count <= 100 && ids.Distinct().Count() == ids.Count)
            .WithErrorCode("meeting_options_invalid");
        RuleFor(x => x.Options.CoOrganizerIds).NotNull()
            .Must(ids => ids is not null && ids.Count <= Organizers.MaxCoOrganizers && ids.Distinct().Count() == ids.Count)
            .WithErrorCode("meeting_options_invalid");
        RuleFor(x => x.Options.ProducerIds).NotNull()
            .Must(ids => ids is not null && ids.Count <= Organizers.MaxCoOrganizers && ids.Distinct().Count() == ids.Count)
            .WithErrorCode("meeting_options_invalid");
        RuleFor(x => x.Options.Interpreters).Must(Interpretation.Valid).WithErrorCode("meeting_interpreters_invalid");
    }
}

public sealed class GetMeetingOptionsHandler(MeetingAccess access) : IRequestHandler<GetMeetingOptions, MeetingOptionsDto>
{
    public async Task<MeetingOptionsDto> Handle(GetMeetingOptions request, CancellationToken ct) =>
        MeetingOptionsDto.Read((await access.RequireAsync(request.MeetingId, ct)).Options);
}

public sealed class UpdateMeetingOptionsHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, BlueChat.Application.Features.Calls.MeetingRooms rooms,
    BlueChat.Application.Features.Calls.CallAccess calls, BlueChat.Infrastructure.Policies.IPolicyResolver policies) : IRequestHandler<UpdateMeetingOptions, MeetingOptionsDto>
{
    public async Task<MeetingOptionsDto> Handle(UpdateMeetingOptions request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        if (!Organizers.Includes(meeting, currentUser.UserId))
        {
            throw AppException.Forbidden("meeting_organizer_only");
        }

        // The template's locked options (T-608) and then the sensitivity label's settings (T-607) win over what was sent.
        var current = MeetingOptionsDto.Read(meeting.Options);
        request = request with { Options = request.Options with { TemplateId = current.TemplateId } };
        if (current.TemplateId is { } templateId && await db.MeetingTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == templateId, ct) is { } template)
        {
            request = request with { Options = MeetingTemplateRules.Lock(request.Options, template) };
        }

        // Reactions off by the organiser's meeting policy (T-614) stay off.
        var organizerPolicy = await policies.MeetingAsync(meeting.OrganizerId, ct);
        if (!organizerPolicy.AllowMeetingReactions)
        {
            request = request with { Options = request.Options with { Reactions = false } };
        }

        // "Prevent copying" only where the organiser's policy lets organisers restrict copying (T-619); no Q&A where it has none (T-620).
        if (!organizerPolicy.CopyRestriction)
        {
            request = request with { Options = request.Options with { PreventCopying = false } };
        }

        if (organizerPolicy.QnAEngagementMode == BlueChat.Infrastructure.Policies.QnAEngagementMode.Disabled)
        {
            request = request with { Options = request.Options with { QaOff = true } };
        }

        // "UsersCanAdmitFromLobby" organisers only (T-757): presenters do not admit in my meetings.
        if (organizerPolicy.UsersCanAdmitFromLobby == BlueChat.Infrastructure.Policies.LobbyAdmitPolicy.OrganizersOnly)
        {
            request = request with { Options = request.Options with { LobbyAdmitters = LobbyAdmitters.Organizers } };
        }

        // No hidden attendee names without "AttendeeIdentityMasking" (T-626); names already hidden stay hidden (T-507).
        if (!organizerPolicy.AttendeeIdentityMasking && !current.HideAttendeeNames)
        {
            request = request with { Options = request.Options with { HideAttendeeNames = false } };
        }

        // No end-to-end encryption where the organiser's policy says "Not enabled" (T-791).
        if (organizerPolicy.MeetingEndToEndEncryption == BlueChat.Infrastructure.Policies.EndToEndCallMode.Disabled)
        {
            request = request with { Options = request.Options with { EndToEndEncryption = false } };
        }

        // No CART captions where the organiser's policy says Disabled (T-797).
        if (organizerPolicy.AllowCartCaptionsScheduling == BlueChat.Infrastructure.Policies.CartCaptionsMode.Disabled)
        {
            request = request with { Options = request.Options with { CartCaptions = false } };
        }

        // No language interpretation where the organiser's policy "prevents the option to be enabled in Meeting Options" (T-770).
        if (organizerPolicy.LiveInterpretationEnabledType == BlueChat.Infrastructure.Policies.LiveInterpretationMode.Disabled)
        {
            request = request with { Options = request.Options with { Interpretation = false, Interpreters = [] } };
        }

        // No verifying guests where the organiser's policy turns anonymous authentication off (T-668).
        if (organizerPolicy.AnonymousUserAuthenticationMethod == BlueChat.Infrastructure.Policies.AnonymousAuthentication.None)
        {
            request = request with { Options = request.Options with { VerifyGuests = false } };
        }

        // Editing display names only where the organiser's policy turns it on (T-664).
        if (!organizerPolicy.ParticipantNameChange)
        {
            request = request with { Options = request.Options with { LetPeopleEditName = false } };
        }

        // Watermarks only where the organiser's policy allows scheduling them (T-627); a sensitivity label may still put them on.
        if (!organizerPolicy.AllowWatermarkForScreenSharing || !organizerPolicy.AllowWatermarkForCameraVideo)
        {
            request = request with { Options = request.Options with
            {
                WatermarkSharedContent = request.Options.WatermarkSharedContent && organizerPolicy.AllowWatermarkForScreenSharing,
                WatermarkVideo = request.Options.WatermarkVideo && organizerPolicy.AllowWatermarkForCameraVideo,
            } };
        }

        // No automatic recording without "AutoRecording" (T-624); who records fixed when organisers may not change it (T-625).
        if (!organizerPolicy.AutoRecording)
        {
            request = request with { Options = request.Options with { RecordAutomatically = false } };
        }

        if (!organizerPolicy.WhoCanRecordAndTranscribeAllowOverride)
        {
            request = request with { Options = request.Options with { Recorders = MeetingOptionsDto.RecordersOf(organizerPolicy) } };
        }

        // The attendee chat (T-647): town halls only, where the organiser's events policy allows it.
        if (request.Options.AttendeeChat && (meeting.Type != MeetingType.TownHall
            || (await policies.EventsAsync(meeting.OrganizerId, ct)).TownhallChatExperience == BlueChat.Infrastructure.Policies.TownhallChat.None))
        {
            request = request with { Options = request.Options with { AttendeeChat = false } };
        }

        // Attendance reports the organiser's meeting policy (T-617), or for an event the events policy (T-646), turns off or keeps on.
        if ((await MeetingOptionsDto.ReportRuleAsync(policies, meeting, ct)).Forced is { } forcedReport)
        {
            request = request with { Options = request.Options with { AttendanceReport = forcedReport } };
        }

        // "Require users to apply a label" (T-610): the organiser's meeting policy, while the organisation has labels.
        if (request.Options.LabelId is null && organizerPolicy.RequireMeetingLabel
            && await db.MeetingLabels.AnyAsync(ct))
        {
            throw AppException.BadRequest("meeting_label_required");
        }

        if (request.Options.LabelId is { } labelId)
        {
            var label = await db.MeetingLabels.AsNoTracking().FirstOrDefaultAsync(l => l.Id == labelId, ct)
                ?? throw AppException.BadRequest("meeting_label_not_found");
            request = request with { Options = MeetingLabelRules.Apply(request.Options, MeetingLabelSettings.Read(label.Settings)) };
        }

        // Co-organisers change the options but not who the co-organisers are.
        var coOrganizers = request.Options.CoOrganizerIds;
        if (meeting.OrganizerId != currentUser.UserId && !coOrganizers.Order().SequenceEqual(MeetingOptionsDto.Read(meeting.Options).CoOrganizerIds.Order()))
        {
            throw AppException.Forbidden("meeting_organizer_only");
        }

        // Co-organisers are people of the organisation invited to the meeting (as in Teams), never the organiser.
        var invited = await db.MeetingInvitees.Where(i => i.MeetingId == meeting.Id && i.UserId != null).Select(i => i.UserId!.Value).ToListAsync(ct);
        if (coOrganizers.Any(id => id == meeting.OrganizerId || !invited.Contains(id)))
        {
            throw AppException.BadRequest("meeting_coorganizer_not_invited");
        }

        var ids = request.Options.PresenterIds;
        if (await db.Users.CountAsync(u => ids.Contains(u.Id) && u.Status == UserStatus.Active, ct) != ids.Count)
        {
            throw AppException.NotFound("user_not_found");
        }

        // Hidden attendee names (T-507; Microsoft Support "Hide attendee names in Microsoft Teams meetings and webinars", read 2026-12-14):
        // "Once Hide attendee names is on, it can't be turned off", and "Who can present" cannot be everyone, who would all be attendees.
        if (MeetingOptionsDto.Read(meeting.Options).HideAttendeeNames && !request.Options.HideAttendeeNames)
        {
            throw AppException.BadRequest("meeting_hidden_names_stay");
        }

        if (request.Options.HideAttendeeNames && request.Options.Presenters == Presenters.Everyone)
        {
            throw AppException.BadRequest("meeting_hidden_names_presenters");
        }

        // The green room (T-600): "set Who can present to Specific people or Only organizers and co-organizers".
        if (request.Options.GreenRoom && meeting.Type == MeetingType.Scheduled && request.Options.Presenters is Presenters.Everyone or Presenters.Organization)
        {
            throw AppException.BadRequest("meeting_green_room_presenters");
        }

        // "Manage what attendees see" (T-601) needs specific presenters.
        if (request.Options.ManageAttendeeView && meeting.Type == MeetingType.Scheduled && request.Options.Presenters != Presenters.Specific)
        {
            throw AppException.BadRequest("meeting_attendee_view_presenters");
        }

        // The applied theme (T-606) is one of the organisation's.
        if (request.Options.ThemeId is { } themeId && !await db.MeetingThemes.AnyAsync(t => t.Id == themeId, ct))
        {
            throw AppException.BadRequest("meeting_theme_not_found");
        }

        // Specific presenters only make sense with that choice; otherwise the list is dropped.
        var options = request.Options.Presenters == Presenters.Specific ? request.Options : request.Options with { PresenterIds = [] };
        // Production control is a town hall's (T-334); specific controllers are people already added to it.
        if (meeting.Type != MeetingType.TownHall)
        {
            options = options with { ProductionControl = ProductionControl.Organizers, ProducerIds = [], AttendeeView = AttendeeView.On };
        }
        else if (options.ProductionControl != ProductionControl.Specific)
        {
            options = options with { ProducerIds = [] };
        }
        else if (options.ProducerIds.Any(id => !options.PresenterIds.Contains(id) && !invited.Contains(id)))
        {
            throw AppException.BadRequest("meeting_producer_not_invited");
        }

        // Interpreters (T-597) are chosen among the invitees; "an interpreter can't be an organizer or co-organizer". Off, the list goes.
        if (!options.Interpretation)
        {
            options = options with { Interpreters = [] };
        }
        else if (options.Interpreters.Any(i => !invited.Contains(i.UserId) || i.UserId == meeting.OrganizerId || coOrganizers.Contains(i.UserId)))
        {
            throw AppException.BadRequest("meeting_interpreter_not_attendee");
        }

        if (meeting.Type == MeetingType.TownHall)
        {
            options = TownHalls.ViewOnly(options); // attendees of a town hall never send audio or video (T-189)
        }
        else if (meeting.Type != MeetingType.Scheduled)
        {
            options = options with { ManageAttendeeView = false };
        }
        else if (options.ManageAttendeeView)
        {
            options = TownHalls.ViewOnly(options); // nor do a managed meeting's attendees (T-601)
        }

        meeting.Options = System.Text.Json.JsonSerializer.Serialize(options, MeetingOptionsDto.Json);
        // CART captions (T-793): a link for the captioner while the option is on; turned off, the link stops working.
        meeting.CartToken = options.CartCaptions
            ? meeting.CartToken ?? Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
            : null;
        // The key hidden attendees' stand-in ids in the meeting chat come from (T-508), made once and never shown.
        if (options.HideAttendeeNames && meeting.NameMaskKey is null)
        {
            meeting.NameMaskKey = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        }

        await db.SaveChangesAsync(ct);
        // A meeting going on takes the new roles and rights at once; everyone sees them.
        if (await rooms.ApplyOptionsAsync(meeting, options, ct) is { } room)
        {
            await calls.PublishAsync(room, "call.changed", ct);
        }

        return options;
    }
}

/// <summary>
/// My own "Show as" for a meeting (T-349): how it counts in my availability for people scheduling with me. Microsoft Support "Schedule a
/// meeting in Microsoft Teams" (read 2026-12-13): the Show As value "for all meetings" is "Busy" by default. Mine only: the organiser's and
/// each invitee's are their own; I must be the organiser or invited.
/// </summary>
public sealed record SetMeetingShowAs(Guid MeetingId, MeetingShowAs ShowAs) : IRequest<MeetingDto>;

public sealed class SetMeetingShowAsValidator : AbstractValidator<SetMeetingShowAs>
{
    public SetMeetingShowAsValidator() => RuleFor(x => x.ShowAs).IsInEnum();
}

public sealed class SetMeetingShowAsHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access) : IRequestHandler<SetMeetingShowAs, MeetingDto>
{
    public async Task<MeetingDto> Handle(SetMeetingShowAs request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        var me = currentUser.UserId;
        if (meeting.OrganizerId != me && !await db.MeetingInvitees.AnyAsync(i => i.MeetingId == meeting.Id && i.UserId == me, ct))
        {
            throw AppException.Forbidden("meeting_not_invited");
        }

        var choice = await db.MeetingShowAs.FirstOrDefaultAsync(s => s.MeetingId == meeting.Id && s.UserId == me, ct);
        if (choice is null)
        {
            db.MeetingShowAs.Add(new MeetingShowAsChoice { MeetingId = meeting.Id, UserId = me, ShowAs = request.ShowAs });
        }
        else
        {
            choice.ShowAs = request.ShowAs;
        }

        await db.SaveChangesAsync(ct);
        return await access.DtoAsync(meeting, ct);
    }
}

/// <summary>When I am reminded of a meeting (T-1005; Microsoft Support "Change the default reminder time", read 2026-12-27: "you still have the choice
/// to specify a custom reminder time for each calendar item"): mine only, for the whole series; null as my settings say.</summary>
public sealed record SetMeetingReminder(Guid MeetingId, int? Minutes) : IRequest<MeetingDto>;

public sealed class SetMeetingReminderValidator : AbstractValidator<SetMeetingReminder>
{
    public SetMeetingReminderValidator() => RuleFor(x => x.Minutes).Must(m => m is null || MeetingReminders.Choices.Contains(m.Value));
}

public sealed class SetMeetingReminderHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access) : IRequestHandler<SetMeetingReminder, MeetingDto>
{
    public async Task<MeetingDto> Handle(SetMeetingReminder request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        var me = currentUser.UserId;
        if (meeting.OrganizerId != me && !await db.MeetingInvitees.AnyAsync(i => i.MeetingId == meeting.Id && i.UserId == me, ct))
        {
            throw AppException.Forbidden("meeting_not_invited");
        }

        var choice = await db.MeetingShowAs.FirstOrDefaultAsync(s => s.MeetingId == meeting.Id && s.UserId == me, ct);
        if (choice is null)
        {
            choice = new MeetingShowAsChoice { MeetingId = meeting.Id, UserId = me, ShowAs = MeetingShowAs.Busy };
            db.MeetingShowAs.Add(choice);
        }

        choice.ReminderMinutes = request.Minutes;
        await db.SaveChangesAsync(ct);
        return await access.DtoAsync(meeting, ct);
    }
}

/// <summary>My own colour categories for a meeting (T-727): mine only, as "Show as"; I must be the organiser or invited. Empty clears them.</summary>
public sealed record SetMeetingCategories(Guid MeetingId, IReadOnlyList<string> Categories) : IRequest<MeetingDto>;

public sealed class SetMeetingCategoriesValidator : AbstractValidator<SetMeetingCategories>
{
    public SetMeetingCategoriesValidator() =>
        RuleFor(x => x.Categories).NotNull().Must(c => c.Count <= MeetingCategories.All.Count && c.All(MeetingCategories.All.Contains))
            .WithErrorCode("meeting_category_invalid");
}

public sealed class SetMeetingCategoriesHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access)
    : IRequestHandler<SetMeetingCategories, MeetingDto>
{
    public async Task<MeetingDto> Handle(SetMeetingCategories request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        var me = currentUser.UserId;
        if (meeting.OrganizerId != me && !await db.MeetingInvitees.AnyAsync(i => i.MeetingId == meeting.Id && i.UserId == me, ct))
        {
            throw AppException.Forbidden("meeting_not_invited");
        }

        // Kept in the order of the palette, each once.
        var value = string.Join(',', MeetingCategories.All.Where(request.Categories.Contains));
        var choice = await db.MeetingCategoryChoices.FirstOrDefaultAsync(c => c.MeetingId == meeting.Id && c.UserId == me, ct);
        if (choice is null)
        {
            db.MeetingCategoryChoices.Add(new MeetingCategoryChoice { MeetingId = meeting.Id, UserId = me, Categories = value });
        }
        else
        {
            choice.Categories = value;
        }

        await db.SaveChangesAsync(ct);
        return await access.DtoAsync(meeting, ct);
    }
}

public sealed class GetChannelMeetingsValidator : AbstractValidator<GetChannelMeetings>
{
    public GetChannelMeetingsValidator() =>
        RuleFor(x => x.To).Must((x, to) => to > x.From && to - x.From <= TimeSpan.FromDays(62)).WithErrorCode("meeting_range_invalid");
}

public sealed class GetChannelMeetingsHandler(BlueChatDbContext db, BlueChat.Application.Features.Teams.ChannelPostAccess channels, MeetingAccess access)
    : IRequestHandler<GetChannelMeetings, IReadOnlyList<MeetingDto>>
{
    public async Task<IReadOnlyList<MeetingDto>> Handle(GetChannelMeetings request, CancellationToken ct)
    {
        var (_, channel) = await channels.RequireChannelAsync(request.TeamId, request.ChannelId, write: false, ct);
        if (channel.Type == ChannelType.Private)
        {
            throw AppException.NotFound("channel_calendar_unavailable");
        }

        var (from, to) = (request.From.ToUniversalTime(), request.To.ToUniversalTime());
        var meetings = await db.Meetings.AsNoTracking()
            .Where(m => m.ChannelId == channel.Id && m.Type != MeetingType.Breakout && (m.Recurrence == null ? m.StartAt < to && m.EndAt > from : m.StartAt < to))
            .OrderBy(m => m.StartAt).ThenBy(m => m.Id).Take(500).ToListAsync(ct);
        return await GetMyMeetingsHandler.ExpandAsync(db, access, meetings, from, to, ct);
    }
}

/// <summary>"To add a channel event to your personal calendar, open the event and select Add to calendar" (T-548; Microsoft Support "See all
/// your meetings in Microsoft Teams", read 2026-12-14): a reader of the meeting's channel puts it in their own calendar, as an optional
/// invitee. Taken back off it, it comes back.</summary>
public sealed record AddChannelMeetingToCalendar(Guid MeetingId) : IRequest<MeetingDto>;

public sealed class AddChannelMeetingToCalendarHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access,
    BlueChat.Application.Features.Teams.ChannelPostAccess channels) : IRequestHandler<AddChannelMeetingToCalendar, MeetingDto>
{
    public async Task<MeetingDto> Handle(AddChannelMeetingToCalendar request, CancellationToken ct)
    {
        var meeting = await db.Meetings.AsNoTracking().FirstOrDefaultAsync(m => m.Id == request.MeetingId && m.ChannelId != null, ct)
            ?? throw AppException.NotFound("meeting_not_found");
        var teamId = await db.Channels.AsNoTracking().Where(c => c.Id == meeting.ChannelId).Select(c => (Guid?)c.TeamId).FirstOrDefaultAsync(ct)
            ?? throw AppException.NotFound("meeting_not_found");
        try
        {
            await channels.RequireChannelAsync(teamId, meeting.ChannelId!.Value, write: false, ct);
        }
        catch (AppException)
        {
            throw AppException.NotFound("meeting_not_found"); // someone outside the channel learns nothing of its meetings
        }

        if (meeting.CancelledAt is not null)
        {
            throw AppException.Conflict("meeting_cancelled");
        }

        if (meeting.OrganizerId != currentUser.UserId)
        {
            var mine = await db.MeetingInvitees.FirstOrDefaultAsync(i => i.MeetingId == meeting.Id && i.UserId == currentUser.UserId, ct);
            if (mine is null)
            {
                db.MeetingInvitees.Add(new MeetingInvitee { MeetingId = meeting.Id, UserId = currentUser.UserId, Required = false });
            }
            else
            {
                mine.RemovedFromCalendar = false;
            }

            await db.SaveChangesAsync(ct);
        }

        return await access.DtoAsync(meeting, ct);
    }
}
