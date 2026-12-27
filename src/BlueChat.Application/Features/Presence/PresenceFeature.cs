using System.Text.Json;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Presence;
using BlueChat.Infrastructure.Realtime;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.Application.Features.Presence;

/// <summary>Presence as others see it (spec 8.5, docs/00 D25). <c>Message</c> is the status message while it lasts;
/// <c>OutOfOffice</c> while the out-of-office period runs.</summary>
public sealed record PresenceDto(Guid UserId, PresenceAvailability Availability, string? Message, bool ShowMessageWhenMessaging,
    bool OutOfOffice, string? OutOfOfficeMessage, string? Activity = null, WorkLocation? WorkLocation = null, bool OutsideWorkHours = false,
    DateTimeOffset? WorkResumesAt = null);

/// <summary>
/// What someone is doing that sets their presence by itself (T-101): in a call or in a meeting (Microsoft Learn presence-admins:
/// "In a call", "In a meeting" are set automatically and rank between Busy and Do not disturb), presenting while their shared
/// screen flows (the same page: "Presenting" is app-configured, shown with the Do not disturb mark). Read from the rooms the media
/// nodes report them in (attendance, refreshed every few seconds).
/// </summary>
public static class PresenceActivities
{
    /// <summary>What someone is doing, and whether an event on their calendar shows them as out of office (T-893).</summary>
    public readonly record struct Doing(string? Activity, bool OutOfOffice = false);

    public const string InACall = "InACall";
    public const string InAMeeting = "InAMeeting";
    public const string Presenting = "Presenting";

    public static async Task<IReadOnlyDictionary<Guid, Doing>> OfAsync(BlueChatDbContext db, IReadOnlyList<Guid> userIds, DateTimeOffset now,
        CancellationToken ct)
    {
        var rows = await (
            from attendance in db.CallAttendance.AsNoTracking()
            join call in db.Calls.AsNoTracking() on attendance.CallId equals call.Id
            where userIds.Contains(attendance.UserId) && attendance.LeftAt == null && call.State != CallState.Ended
            select new { attendance.UserId, attendance.Presenting, Meeting = db.Meetings.Any(m => m.ConversationId == call.ConversationId) })
            .ToListAsync(ct);
        var activities = rows.GroupBy(r => r.UserId).ToDictionary(g => g.Key, g => g.Any(r => r.Presenting) ? Presenting : g.Any(r => r.Meeting) ? InAMeeting : InACall);
        // Sharing their screen without Do not disturb (T-892): in the call or meeting they share in, as others see it.
        var presenters = activities.Where(a => a.Value == Presenting).Select(a => a.Key).ToList();
        if (presenters.Count > 0)
        {
            var settings = await db.UserSettings.AsNoTracking().Where(s => presenters.Contains(s.UserId)).Select(s => new { s.UserId, s.Settings }).ToListAsync(ct);
            foreach (var userId in settings.Where(s => DoNotDisturb.StaysAvailableWhenSharing(s.Settings)).Select(s => s.UserId))
            {
                activities[userId] = rows.Any(r => r.UserId == userId && r.Meeting) ? InAMeeting : InACall;
            }
        }

        var calendar = await OnCalendarAsync(db, userIds, now, ct);
        return userIds.Distinct().Select(id => (Id: id, Doing: new Doing(
                activities.GetValueOrDefault(id) ?? (calendar.Any(c => c.UserId == id && c.ShowAs is MeetingShowAs.Busy or MeetingShowAs.Tentative) ? InAMeeting : null),
                calendar.Any(c => c.UserId == id && c.ShowAs == MeetingShowAs.OutOfOffice))))
            .Where(d => d.Doing != default).ToDictionary(d => d.Id, d => d.Doing);
    }

    /// <summary>People whose calendar has a meeting going on now (T-101): Microsoft Learn presence-admins (updated 2026-07-28, read
    /// 2026-12-06): status is based "on their Outlook calendar (for example, whether they're In a meeting)". A meeting counts for its
    /// organiser and for invitees who did not decline it, unless it (or that occurrence) was cancelled, as each of them shows it (T-893,
    /// "Show as"): Free does not count, and "Out of Office is used when ... your calendar has an event set to show as "Out of Office""
    /// (the same page, updated 2026-12-09, read 2026-12-22).</summary>
    private static async Task<IReadOnlyList<(Guid UserId, MeetingShowAs ShowAs)>> OnCalendarAsync(BlueChatDbContext db, IReadOnlyList<Guid> userIds, DateTimeOffset now, CancellationToken ct)
    {
        if (userIds.Count == 0)
        {
            return [];
        }

        var invited = db.MeetingInvitees.Where(i => i.UserId != null && userIds.Contains(i.UserId.Value) && i.Response != MeetingResponse.Declined);
        var meetings = await db.Meetings.AsNoTracking()
            .Where(m => m.Type != MeetingType.Breakout && m.CancelledAt == null && m.StartAt <= now
                && (m.Recurrence != null || m.EndAt > now)
                && (m.ChannelId == null || db.Channels.Any(c => c.Id == m.ChannelId && db.Teams.Any(t => t.Id == c.TeamId))) // not of a deleted team (BUG-212)
                && (userIds.Contains(m.OrganizerId) || invited.Any(i => i.MeetingId == m.Id)))
            .OrderByDescending(m => m.StartAt).Take(500).ToListAsync(ct);
        // The occurrences of a series going on now, by when the rule puts them: not everyone is invited to each (T-960, T-1013).
        var going = new Dictionary<Guid, List<DateTimeOffset>>();
        var live = new List<Meeting>();
        var recurringIds = meetings.Where(m => m.Recurrence is not null).Select(m => m.Id).ToList();
        var exceptions = await db.MeetingOccurrences.AsNoTracking().Where(o => recurringIds.Contains(o.MeetingId)).ToListAsync(ct);
        foreach (var meeting in meetings)
        {
            if (meeting.Recurrence is null)
            {
                live.Add(meeting);
                continue;
            }

            var changed = exceptions.Where(o => o.MeetingId == meeting.Id).ToDictionary(o => o.OriginalStart);
            var regular = Recurrence.Occurrences(meeting.StartAt, meeting.TimeZone, meeting.Recurrence, now - Recurrence.Reach(meeting), now.AddSeconds(1))
                .Where(start => !changed.ContainsKey(start) && start <= now && Recurrence.EndOf(meeting, start) > now);
            going[meeting.Id] = [.. regular, .. changed.Values.Where(o => !o.Cancelled && o.StartAt <= now && o.EndAt > now).Select(o => o.OriginalStart)];
            if (going[meeting.Id].Count > 0)
            {
                live.Add(meeting);
            }
        }

        if (live.Count == 0)
        {
            return [];
        }

        var liveIds = live.Select(m => m.Id).ToList();
        var invitees = (await invited.AsNoTracking().Where(i => liveIds.Contains(i.MeetingId)).ToListAsync(ct))
            .Where(i => !going.TryGetValue(i.MeetingId, out var starts) || starts.Any(i.IsInvitedTo));
        var shown = await db.MeetingShowAs.AsNoTracking().Where(s => liveIds.Contains(s.MeetingId) && userIds.Contains(s.UserId))
            .ToDictionaryAsync(s => (s.MeetingId, s.UserId), s => s.ShowAs, ct);
        return live.Select(m => (MeetingId: m.Id, UserId: m.OrganizerId)).Where(p => userIds.Contains(p.UserId))
            .Concat(invitees.Select(i => (i.MeetingId, UserId: i.UserId!.Value))).Distinct()
            .Select(p => (p.UserId, shown.GetValueOrDefault(p, MeetingShowAs.Busy))).ToList();
    }
}

/// <summary>The caller's own presence and what they set.</summary>
public sealed record MyPresenceDto(PresenceDto Presence, PresenceAvailability? SetStatus, DateTimeOffset? SetStatusUntil, DateTimeOffset? MessageUntil,
    DateTimeOffset? OutOfOfficeStart, DateTimeOffset? OutOfOfficeEnd, IReadOnlyList<Guid> PriorityAccess,
    IReadOnlyDictionary<Guid, string>? PriorityNames = null, DateTimeOffset? WorkLocationUntil = null,
    IReadOnlyList<WorkLocation?>? WorkPlan = null, string? WorkPlanTimeZone = null, int? WorkStartMinute = null, int? WorkEndMinute = null,
    int? WorkDays = null, IReadOnlyList<int>? WorkHoursByDay = null,
    /// <summary>My work location is kept to myself (T-776); <see cref="Presence"/> still shows it to me.</summary>
    bool HideWorkLocation = false);

public static class PresenceRules
{
    public const int MaxMessage = 280;
    public const int MaxIds = 200;
    public const int MaxPriority = 100;

    /// <summary>Microsoft Learn presence-admins (updated 2026-07-28, read 2026-11-30), "from most to least available":
    /// Available, Busy, In a meeting, In a call, Do not disturb, Be right back, Away, Offline.</summary>
    public static int Rank(PresenceAvailability availability) => availability switch
    {
        PresenceAvailability.Available => 0,
        PresenceAvailability.Busy => 1,
        PresenceAvailability.DoNotDisturb => 4,
        PresenceAvailability.BeRightBack => 5,
        PresenceAvailability.Away => 6,
        _ => 7,
    };

    /// <summary>When no duration is chosen: "Appear offline" indefinitely, Busy or Do not disturb "For 1 day", any other
    /// status "For 7 days" (same source).</summary>
    public static DateTimeOffset? DefaultUntil(PresenceAvailability status, DateTimeOffset now) => status switch
    {
        PresenceAvailability.Offline => null,
        PresenceAvailability.Busy or PresenceAvailability.DoNotDisturb => now.AddDays(1),
        _ => now.AddDays(7),
    };

    /// <summary>"The device where they were active most recently determines their presence": in use → Available, idle →
    /// Away, nothing open → Offline. A status the person set can only make them less available ("a more available status
    /// will not override a less available status"); "Appear offline" always shows Offline.</summary>
    public static PresenceAvailability Effective(PresenceSettings? settings, IReadOnlyList<DevicePresence> devices, DateTimeOffset now, string? activity = null)
    {
        var latest = devices.OrderByDescending(device => device.LastActiveAt).FirstOrDefault();
        var auto = latest is null ? PresenceAvailability.Offline : latest.Active ? PresenceAvailability.Available : PresenceAvailability.Away;
        // In a call or a meeting: busy, whatever the device says (a call keeps going while the person looks elsewhere); presenting:
        // Do not disturb.
        if (activity is not null)
        {
            auto = activity == PresenceActivities.Presenting ? PresenceAvailability.DoNotDisturb : PresenceAvailability.Busy;
        }

        if (!SetByHand(settings, now))
        {
            return auto;
        }

        // In a call or a meeting any status may be picked and it lasts for it; otherwise a status only lowers what was worked out
        // (Microsoft Learn presence-admins, updated 2026-07-28: "Users in a call or in a meeting can select any status, and it lasts
        // during the call or the meeting. Otherwise, users can select any status that is less available …", BUG-149).
        var set = settings!.Status!.Value;
        return activity is not null || set == PresenceAvailability.Offline || Rank(set) > Rank(auto) ? set : auto;
    }

    private static bool SetByHand(PresenceSettings? settings, DateTimeOffset now) =>
        settings?.Status is not null && (settings.StatusUntil is null || settings.StatusUntil > now);

    public static PresenceDto ToDto(Guid userId, PresenceSettings? settings, IReadOnlyList<DevicePresence> devices, DateTimeOffset now,
        PresenceActivities.Doing doing = default)
    {
        var activity = doing.Activity;
        var messageLive = settings?.Message is not null && (settings.MessageUntil is null || settings.MessageUntil > now);
        var awaySet = settings?.OutOfOfficeStart is { } start && start <= now && (settings.OutOfOfficeEnd is null || settings.OutOfOfficeEnd > now);
        var outOfOffice = awaySet || doing.OutOfOffice;
        var availability = Effective(settings, devices, now, activity);
        // The activity shows only while it is what others see: a status set by hand is shown instead (BUG-149).
        var shown = !SetByHand(settings, now) && (activity == PresenceActivities.Presenting ? availability == PresenceAvailability.DoNotDisturb
            : availability == PresenceAvailability.Busy);
        return new PresenceDto(userId, availability, messageLive ? settings!.Message : null,
            messageLive && settings!.ShowMessageWhenMessaging, outOfOffice, awaySet ? settings!.OutOfOfficeMessage : null,
            shown ? activity : null, settings?.HideWorkLocation == true ? null : LocationOf(settings, now),
            OutsideWorkHours(settings, now), OutsideWorkHours(settings, now) ? WorkResumesAt(settings, now) : null);
    }

    /// <summary>Where the person works now: today's location, else the week's plan (none while out of office).</summary>
    public static WorkLocation? LocationOf(PresenceSettings? settings, DateTimeOffset now)
    {
        var outOfOffice = settings?.OutOfOfficeStart is { } start && start <= now && (settings.OutOfOfficeEnd is null || settings.OutOfOfficeEnd > now);
        return settings?.WorkLocation is not null && settings.WorkLocationUntil > now ? settings.WorkLocation : outOfOffice ? null : PlannedLocation(settings, now);
    }

    /// <summary>When the person's next work hours start after <c>now</c> (T-486), within a week; null without work hours.</summary>
    public static DateTimeOffset? WorkResumesAt(PresenceSettings? settings, DateTimeOffset now)
    {
        if (WorkZone(settings) is not { } zone)
        {
            return null;
        }

        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        for (var offset = 0; offset <= 7; offset++)
        {
            var day = today.AddDays(offset);
            foreach (var span in WorkSpans(settings!, day.DayOfWeek))
            {
                var local = day.AddMinutes(span.Start);
                var at = new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
                if (at > now)
                {
                    return at;
                }
            }
        }

        return null;
    }

    /// <summary>Whether <c>now</c> is outside the person's work hours (T-482), in the time zone they were set in.</summary>
    public static bool OutsideWorkHours(PresenceSettings? settings, DateTimeOffset now)
    {
        if (WorkZone(settings) is not { } zone)
        {
            return false;
        }

        var local = TimeZoneInfo.ConvertTime(now, zone);
        var minute = local.Hour * 60 + local.Minute;
        return !WorkSpans(settings!, local.DayOfWeek).Any(span => minute >= span.Start && minute < span.End);
    }

    /// <summary>The time zone of the person's work hours, or null when they set none.</summary>
    public static TimeZoneInfo? WorkZone(PresenceSettings? settings) =>
        settings is { WorkStartMinute: not null, WorkEndMinute: not null, WorkDays: not null }
            && TimeZoneInfo.TryFindSystemTimeZoneById(settings.WorkPlanTimeZone ?? "UTC", out var zone) ? zone : null;

    /// <summary>The work hours on one day of the week (T-482, T-490): the day's own when set, else the same for every day; null on a day off.</summary>
    public static (int Start, int End)? WorkSpan(PresenceSettings settings, DayOfWeek day)
    {
        if (settings is not { WorkStartMinute: { } start, WorkEndMinute: { } end, WorkDays: { } days } || (days & (1 << (int)day)) == 0)
        {
            return null;
        }

        var byDay = ReadHoursByDay(settings);
        return byDay is null ? (start, end) : (byDay[(int)day * 2], byDay[(int)day * 2 + 1]);
    }

    /// <summary>All the work hours on one day (T-777, "Add work hours ... to add another range of work hours for that day"): the first span,
    /// then the second when the day has one (minutes 14–27 of <see cref="PresenceSettings.WorkHoursByDay"/>, 0–0 for none).</summary>
    public static IReadOnlyList<(int Start, int End)> WorkSpans(PresenceSettings settings, DayOfWeek day)
    {
        if (WorkSpan(settings, day) is not { } first)
        {
            return [];
        }

        var byDay = ReadHoursByDay(settings);
        return byDay is { Count: 28 } && byDay[14 + (int)day * 2 + 1] > 0 ? [first, (byDay[14 + (int)day * 2], byDay[14 + (int)day * 2 + 1])] : [first];
    }

    public static IReadOnlyList<int>? ReadHoursByDay(PresenceSettings? settings) =>
        settings?.WorkHoursByDay is { } json && JsonSerializer.Deserialize<List<int>>(json, Json) is { Count: 14 or 28 } list ? list : null;

    /// <summary>Where my usual week puts me today (T-479), in the time zone the plan was made in.</summary>
    public static WorkLocation? PlannedLocation(PresenceSettings? settings, DateTimeOffset now)
    {
        if (settings?.WorkPlan is not { } json || !TimeZoneInfo.TryFindSystemTimeZoneById(settings.WorkPlanTimeZone ?? "UTC", out var zone))
        {
            return null;
        }

        var days = JsonSerializer.Deserialize<List<WorkLocation?>>(json, Json);
        var today = (int)TimeZoneInfo.ConvertTime(now, zone).DayOfWeek;
        return days is { Count: 7 } ? days[today] : null;
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The plan as stored and sent: seven entries, Sunday first.</summary>
    public static IReadOnlyList<WorkLocation?>? ReadPlan(PresenceSettings? settings) =>
        settings?.WorkPlan is { } json ? JsonSerializer.Deserialize<List<WorkLocation?>>(json, Json) : null;

    public static string WritePlan(IReadOnlyList<WorkLocation?> days) => JsonSerializer.Serialize(days, Json);
}

/// <summary>Reads presence and tells watchers of changes.</summary>
public sealed class PresenceService(BlueChatDbContext db, ICurrentUser currentUser, PresenceStore store, IUserEventPublisher events, TimeProvider clock)
{
    public DateTimeOffset Now => clock.GetUtcNow();

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<PresenceDto> OfAsync(Guid userId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var settings = await db.PresenceSettings.AsNoTracking().FirstOrDefaultAsync(item => item.UserId == userId, ct);
        var activity = (await PresenceActivities.OfAsync(db, [userId], now, ct)).GetValueOrDefault(userId);
        return PresenceRules.ToDto(userId, settings, await store.DevicesAsync(currentUser.TenantId, userId, now), now, activity);
    }

    /// <summary>Runs a change of the caller's presence and tells their watchers (and their own sessions) if what others
    /// see changed.</summary>
    public async Task<PresenceDto> ChangeAsync(Func<Task> change, CancellationToken ct)
    {
        var before = await OfAsync(currentUser.UserId, ct);
        await change();
        var after = await OfAsync(currentUser.UserId, ct);
        if (after != before)
        {
            var now = clock.GetUtcNow();
            var payload = JsonSerializer.SerializeToElement(after, Json);
            var recipients = (await store.WatchersAsync(currentUser.TenantId, currentUser.UserId, now)).Append(currentUser.UserId).Distinct();
            await events.PublishManyAsync(recipients.Select(user => new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, user, "presence.changed", payload, now)).ToList(), ct);
        }

        return after;
    }

    public async Task<PresenceSettings> SettingsForUpdateAsync(CancellationToken ct)
    {
        var settings = await db.PresenceSettings.FirstOrDefaultAsync(item => item.UserId == currentUser.UserId, ct);
        if (settings is null)
        {
            settings = new PresenceSettings { UserId = currentUser.UserId };
            db.PresenceSettings.Add(settings);
        }

        return settings;
    }
}

/// <summary>People's presence. <c>AsOrganisation</c>: the organisation's application (Presence.Read.All, Graph getPresencesByUserId with
/// the application permission) — people of its own organisation only, and it subscribes to nothing.</summary>
public sealed record GetPresence(IReadOnlyList<Guid> UserIds, bool AsOrganisation = false) : IRequest<IReadOnlyList<PresenceDto>>;

public sealed record GetMyPresence : IRequest<MyPresenceDto>;

/// <summary>A client's heartbeat: every 30 seconds, and at once when its user becomes active or idle. <c>Platform</c> ("windows",
/// "web", "android", "ios") feeds the device usage report (T-241) while the person is active.</summary>
public sealed record PresenceHeartbeat(string DeviceId, bool Active, string? Platform = null) : IRequest<PresenceDto>;

/// <summary>Sets (or with null resets) the caller's status; <c>Until</c> null takes Microsoft's default duration.</summary>
public sealed record SetPresenceStatus(PresenceAvailability? Status, DateTimeOffset? Until) : IRequest<MyPresenceDto>;

/// <summary>Sets (or with an empty text clears) the status message.</summary>
public sealed record SetPresenceMessage(string? Message, DateTimeOffset? Until, bool ShowWhenMessaging) : IRequest<MyPresenceDto>;

/// <summary>Sets (or with null clears) where the caller works today (T-476), until the end of their day: <c>Until</c> is required with a
/// location and at most a day ahead.</summary>
public sealed record SetWorkLocation(WorkLocation? Location, DateTimeOffset? Until) : IRequest<MyPresenceDto>;

/// <summary>My usual week (T-479): seven work locations or nulls, Sunday first, in <c>TimeZone</c>; null days clear the plan.
/// Microsoft: in calendar settings, "Work hours and location", a location for each workday (support.microsoft.com, "Set your work
/// location in Microsoft Teams", read 2026-12-14).</summary>
public sealed record SetWorkPlan(IReadOnlyList<WorkLocation?>? Days, string? TimeZone,
    /// <summary>Share my work location with people in my organisation (T-776); null keeps the choice.</summary>
    bool? ShareLocation = null) : IRequest<MyPresenceDto>;

/// <summary>My work hours (T-482): the same start and end (minutes after midnight) on the days in <c>Days</c> (a bit per day, Sunday
/// bit 0), in <c>TimeZone</c>; <c>Days</c> null clears them.</summary>
public sealed record SetWorkHours(int? StartMinute, int? EndMinute, int? Days, string? TimeZone, IReadOnlyList<int>? ByDay = null)
    : IRequest<MyPresenceDto>;

public sealed record SetOutOfOffice(DateTimeOffset? Start, DateTimeOffset? End, string? Message) : IRequest<MyPresenceDto>;

/// <summary>People whose messages and calls still come through while the caller is in Do not disturb.</summary>
public sealed record SetPriorityAccess(IReadOnlyList<Guid> UserIds) : IRequest<MyPresenceDto>;

public sealed class GetPresenceValidator : AbstractValidator<GetPresence>
{
    public GetPresenceValidator() => RuleFor(request => request.UserIds).NotNull().Must(ids => ids.Count is > 0 and <= PresenceRules.MaxIds)
        .WithErrorCode("presence_ids_invalid");
}

public sealed class PresenceHeartbeatValidator : AbstractValidator<PresenceHeartbeat>
{
    public PresenceHeartbeatValidator()
    {
        RuleFor(request => request.DeviceId).NotEmpty().MaximumLength(64).Matches("^[A-Za-z0-9_-]+$").WithErrorCode("presence_device_invalid");
        RuleFor(request => request.Platform).Must(platform => platform is null || BlueChat.Application.Features.Admin.DeviceUsage.Parse(platform) is not null)
            .WithErrorCode("presence_device_invalid");
    }
}

public sealed class SetPresenceStatusValidator : AbstractValidator<SetPresenceStatus>
{
    public SetPresenceStatusValidator() => RuleFor(request => request.Status).IsInEnum();
}

public sealed class SetPresenceMessageValidator : AbstractValidator<SetPresenceMessage>
{
    public SetPresenceMessageValidator() => RuleFor(request => request.Message).MaximumLength(PresenceRules.MaxMessage).WithErrorCode("presence_message_invalid");
}

public sealed class SetOutOfOfficeValidator : AbstractValidator<SetOutOfOffice>
{
    public SetOutOfOfficeValidator()
    {
        RuleFor(request => request.Message).MaximumLength(PresenceRules.MaxMessage).WithErrorCode("presence_message_invalid");
        RuleFor(request => request).Must(request => request.Start is null ? request.End is null && request.Message is null
                : request.End is null || request.End > request.Start)
            .WithErrorCode("out_of_office_invalid");
    }
}

public sealed class SetPriorityAccessValidator : AbstractValidator<SetPriorityAccess>
{
    public SetPriorityAccessValidator() => RuleFor(request => request.UserIds).NotNull().Must(ids => ids.Count <= PresenceRules.MaxPriority)
        .WithErrorCode("presence_ids_invalid");
}

public sealed class GetPresenceHandler(BlueChatDbContext db, ICurrentUser currentUser, PresenceStore store, TimeProvider clock,
    ExternalAccess access, IServiceScopeFactory scopes, BlueChat.Infrastructure.Policies.IPolicyResolver policies,
    BlueChat.Infrastructure.Tenancy.ITenantContext tenantContext) : IRequestHandler<GetPresence, IReadOnlyList<PresenceDto>>
{
    public async Task<IReadOnlyList<PresenceDto>> Handle(GetPresence request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var ids = request.UserIds.Distinct().ToList();
        // People of the caller's organisation only (the tenant filter); others are simply left out. Stand-ins for people of
        // another organisation (D88) are answered from their own organisation.
        var people = await db.Users.AsNoTracking().Where(user => ids.Contains(user.Id))
            .Select(user => new { user.Id, user.ExternalTenantId, user.BlueIdUserId }).ToListAsync(ct);
        var known = people.Where(p => p.ExternalTenantId is null).Select(p => p.Id).ToList();
        var settings = await db.PresenceSettings.AsNoTracking().Where(item => known.Contains(item.UserId)).ToDictionaryAsync(item => item.UserId, ct);
        var tenantId = request.AsOrganisation ? tenantContext.TenantId!.Value : currentUser.TenantId;
        if (!request.AsOrganisation)
        {
            await store.WatchAsync(tenantId, currentUser.UserId, known, now);
        }

        var activities = await PresenceActivities.OfAsync(db, known, now, ct);
        var result = new List<PresenceDto>();
        foreach (var id in known)
        {
            result.Add(PresenceRules.ToDto(id, settings.GetValueOrDefault(id), await store.DevicesAsync(tenantId, id, now), now,
                activities.GetValueOrDefault(id)));
        }

        foreach (var partner in people.Where(p => p.ExternalTenantId is not null && !request.AsOrganisation).GroupBy(p => p.ExternalTenantId!.Value))
        {
            result.AddRange(await ExternalAsync(partner.Key, partner.ToDictionary(p => p.BlueIdUserId, p => p.Id), now, ct));
        }

        return result;
    }

    /// <summary>
    /// People of another organisation met through external access (T-239, D88): Microsoft Learn "Manage external meetings and chat"
    /// (updated 2026-08-07, read 2026-12-08) lets them see each other's presence while both organisations allow it. Read in their own
    /// organisation, as them; what is shown is availability, the call/meeting activity and out of office, never their notes. A
    /// change there is not pushed across: the client asks again every minute.
    /// </summary>
    private async Task<IReadOnlyList<PresenceDto>> ExternalAsync(Guid partnerTenantId, IReadOnlyDictionary<string, Guid> standIns, DateTimeOffset now,
        CancellationToken ct)
    {
        var mine = await db.Tenants.AsNoTracking().Where(t => t.Id == currentUser.TenantId).Select(t => t.BlueIdTenantId).SingleAsync(ct);
        // Not of an organisation in privacy mode (T-896), whatever its external access says.
        var theirs = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.Id == partnerTenantId && !t.PresencePrivacyMode && t.DeletedAt == null && t.Status == TenantStatus.Active).Select(t => t.BlueIdTenantId).SingleOrDefaultAsync(ct);
        if (theirs is null || await access.BetweenAsync(mine, theirs, ct) is not { ExternalOutbound: true }
            || !(await policies.ExternalAccessAsync(currentUser.UserId, ct)).AllowExternalChat)
        {
            return [];
        }

        var subjects = standIns.Keys.ToList();
        var them = await db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.TenantId == partnerTenantId && subjects.Contains(u.BlueIdUserId) && u.DeletedAt == null && u.Status == UserStatus.Active
                && u.ExternalTenantId == null && !u.IsGuest)
            .Select(u => new { u.Id, u.BlueIdUserId, u.Email }).ToListAsync(ct);
        if (them.Count == 0)
        {
            return [];
        }

        await using var scope = scopes.CreateAsyncScope();
        if (await scope.ServiceProvider.GetRequiredService<JobIdentity>().ActAsAsync(partnerTenantId, them[0].Id, ct) != ResolveFailure.None)
        {
            return [];
        }

        var theirDb = scope.ServiceProvider.GetRequiredService<BlueChatDbContext>();
        // Each person's own external access policy too (their organisation's).
        var theirPolicies = scope.ServiceProvider.GetRequiredService<BlueChat.Infrastructure.Policies.IPolicyResolver>();
        // Blocking (T-239) hides presence both ways: "they also can't view your status".
        var me = await db.Users.AsNoTracking().Where(u => u.Id == currentUser.UserId).Select(u => new { u.BlueIdUserId, u.Email }).SingleAsync(ct);
        var iBlocked = await (from member in db.ConversationMembers.AsNoTracking()
                              join chat in db.Conversations.AsNoTracking() on member.ConversationId equals chat.Id
                              where member.UserId == currentUser.UserId && member.ExternalState == ExternalChatState.Blocked && chat.FederationId != null
                              select new { chat.DirectUserOneId, chat.DirectUserTwoId }).ToListAsync(ct);
        var myPolicy = await policies.ExternalAccessAsync(currentUser.UserId, ct);
        var allowed = new List<Guid>();
        foreach (var person in them)
        {
            var standIn = standIns[person.BlueIdUserId];
            if ((await theirPolicies.ExternalAccessAsync(person.Id, ct)).Allows(me.Email) && myPolicy.Allows(person.Email)
                && !iBlocked.Any(c => c.DirectUserOneId == standIn || c.DirectUserTwoId == standIn)
                && !await BlueChat.Application.Features.Chat.ExternalPeople.BlockedByAsync(db, partnerTenantId, person.Id, me.BlueIdUserId, currentUser.TenantId, ct)
                && !await BlueChat.Application.Features.Chat.ExternalBlocklist.BetweenAsync(db, currentUser.TenantId, me.Email, partnerTenantId, person.Email, ct))
            {
                allowed.Add(person.Id);
            }
        }

        them = them.Where(t => allowed.Contains(t.Id)).ToList();
        var ids = allowed;
        var settings = await theirDb.PresenceSettings.AsNoTracking().Where(item => ids.Contains(item.UserId)).ToDictionaryAsync(item => item.UserId, ct);
        var activities = await PresenceActivities.OfAsync(theirDb, ids, now, ct);
        var result = new List<PresenceDto>();
        foreach (var person in them)
        {
            var seen = PresenceRules.ToDto(standIns[person.BlueIdUserId], settings.GetValueOrDefault(person.Id),
                await store.DevicesAsync(partnerTenantId, person.Id, now), now, activities.GetValueOrDefault(person.Id));
            result.Add(seen with { Message = null, ShowMessageWhenMessaging = false, OutOfOfficeMessage = null });
        }

        return result;
    }
}

internal static class MyPresence
{
    public static async Task<MyPresenceDto> LoadAsync(BlueChatDbContext db, ICurrentUser currentUser, PresenceService presence, CancellationToken ct)
    {
        var settings = await db.PresenceSettings.AsNoTracking().FirstOrDefaultAsync(item => item.UserId == currentUser.UserId, ct);
        var priority = settings is null ? [] : JsonSerializer.Deserialize<List<Guid>>(settings.PriorityAccess) ?? [];
        // Their names, for the settings screen (people of this organisation: the tenant filter keeps it to it).
        var names = await db.Users.AsNoTracking().Where(u => priority.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        var own = await presence.OfAsync(currentUser.UserId, ct);
        if (settings?.HideWorkLocation == true)
        {
            own = own with { WorkLocation = PresenceRules.LocationOf(settings, presence.Now) };
        }

        return new MyPresenceDto(own, settings?.Status, settings?.StatusUntil, settings?.MessageUntil,
            settings?.OutOfOfficeStart, settings?.OutOfOfficeEnd, priority, names,
            settings?.WorkLocation is not null && settings.WorkLocationUntil > presence.Now ? settings.WorkLocationUntil : null,
            PresenceRules.ReadPlan(settings), settings?.WorkPlan is null && settings?.WorkDays is null ? null : settings!.WorkPlanTimeZone,
            settings?.WorkStartMinute, settings?.WorkEndMinute, settings?.WorkDays, PresenceRules.ReadHoursByDay(settings), settings?.HideWorkLocation == true);
    }
}

public sealed class GetMyPresenceHandler(BlueChatDbContext db, ICurrentUser currentUser, PresenceService presence) : IRequestHandler<GetMyPresence, MyPresenceDto>
{
    public Task<MyPresenceDto> Handle(GetMyPresence request, CancellationToken ct) => MyPresence.LoadAsync(db, currentUser, presence, ct);
}

public sealed class PresenceHeartbeatHandler(ICurrentUser currentUser, PresenceStore store, PresenceService presence, TimeProvider clock,
    BlueChat.Application.Features.Admin.DeviceUsage devices)
    : IRequestHandler<PresenceHeartbeat, PresenceDto>
{
    public async Task<PresenceDto> Handle(PresenceHeartbeat request, CancellationToken ct)
    {
        if (request.Active && BlueChat.Application.Features.Admin.DeviceUsage.Parse(request.Platform) is { } platform)
        {
            await devices.RecordAsync(platform, ct);
        }

        return await presence.ChangeAsync(() => store.BeatAsync(currentUser.TenantId, currentUser.UserId, request.DeviceId, request.Active, clock.GetUtcNow()), ct);
    }
}

public sealed class SetPresenceStatusHandler(BlueChatDbContext db, ICurrentUser currentUser, PresenceService presence, TimeProvider clock)
    : IRequestHandler<SetPresenceStatus, MyPresenceDto>
{
    public async Task<MyPresenceDto> Handle(SetPresenceStatus request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (request.Until is { } until && until <= now)
        {
            throw AppException.BadRequest("presence_until_invalid");
        }

        await presence.ChangeAsync(async () =>
        {
            var settings = await presence.SettingsForUpdateAsync(ct);
            settings.Status = request.Status;
            settings.StatusUntil = request.Status is { } status ? request.Until ?? PresenceRules.DefaultUntil(status, now) : null;
            await db.SaveChangesAsync(ct);
        }, ct);
        return await MyPresence.LoadAsync(db, currentUser, presence, ct);
    }
}

public sealed class SetPresenceMessageHandler(BlueChatDbContext db, ICurrentUser currentUser, PresenceService presence, TimeProvider clock)
    : IRequestHandler<SetPresenceMessage, MyPresenceDto>
{
    public async Task<MyPresenceDto> Handle(SetPresenceMessage request, CancellationToken ct)
    {
        if (request.Until is { } until && until <= clock.GetUtcNow())
        {
            throw AppException.BadRequest("presence_until_invalid");
        }

        await presence.ChangeAsync(async () =>
        {
            var settings = await presence.SettingsForUpdateAsync(ct);
            var text = string.IsNullOrWhiteSpace(request.Message) ? null : request.Message.Trim();
            settings.Message = text;
            settings.MessageUntil = text is null ? null : request.Until;
            settings.ShowMessageWhenMessaging = text is not null && request.ShowWhenMessaging;
            await db.SaveChangesAsync(ct);
        }, ct);
        return await MyPresence.LoadAsync(db, currentUser, presence, ct);
    }
}

public sealed class SetWorkLocationValidator : AbstractValidator<SetWorkLocation>
{
    public SetWorkLocationValidator() => RuleFor(request => request.Location).IsInEnum().WithErrorCode("work_location_invalid");
}

public sealed class SetWorkPlanValidator : AbstractValidator<SetWorkPlan>
{
    public SetWorkPlanValidator()
    {
        RuleFor(request => request.Days).Must(days => days is null || (days.Count == 7 && days.All(day => day is null || Enum.IsDefined(day.Value))))
            .WithErrorCode("work_location_invalid");
        RuleFor(request => request.TimeZone).Must(zone => zone is { Length: <= 64 } && TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _))
            .When(request => request.Days is not null).WithErrorCode("unknown_time_zone");
    }
}

public sealed class SetWorkHoursValidator : AbstractValidator<SetWorkHours>
{
    public SetWorkHoursValidator()
    {
        RuleFor(request => request).Must(request => request.StartMinute is >= 0 and < 1440 && request.EndMinute is > 0 and <= 1440
                && request.StartMinute < request.EndMinute && request.Days is > 0 and < 128)
            .When(request => request.Days is not null).WithErrorCode("work_hours_invalid");
        // Different hours each day (T-490): start and end for each of the 7 days, Sunday first; each working day a real span.
        // A second range on a day (T-777): 14 more numbers, 0–0 for none, else after the first range ends.
        RuleFor(request => request.ByDay).Must((request, byDay) => byDay!.Count is 14 or 28 && Enumerable.Range(0, 7)
                .All(day => (request.Days!.Value & (1 << day)) == 0 || byDay[day * 2] is >= 0 and < 1440 && byDay[day * 2 + 1] is > 0 and <= 1440
                    && byDay[day * 2] < byDay[day * 2 + 1]
                    && (byDay.Count == 14 || byDay[14 + day * 2] == 0 && byDay[15 + day * 2] == 0
                        || byDay[14 + day * 2] >= byDay[day * 2 + 1] && byDay[14 + day * 2] < byDay[15 + day * 2] && byDay[15 + day * 2] <= 1440)))
            .When(request => request.Days is not null && request.ByDay is not null).WithErrorCode("work_hours_invalid");
        RuleFor(request => request.TimeZone).Must(zone => zone is { Length: <= 64 } && TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _))
            .When(request => request.Days is not null).WithErrorCode("unknown_time_zone");
    }
}

public sealed class SetWorkHoursHandler(BlueChatDbContext db, ICurrentUser currentUser, PresenceService presence) : IRequestHandler<SetWorkHours, MyPresenceDto>
{
    public async Task<MyPresenceDto> Handle(SetWorkHours request, CancellationToken ct)
    {
        await presence.ChangeAsync(async () =>
        {
            var settings = await presence.SettingsForUpdateAsync(ct);
            var set = request.Days is not null;
            settings.WorkStartMinute = set ? request.StartMinute : null;
            settings.WorkEndMinute = set ? request.EndMinute : null;
            settings.WorkDays = set ? request.Days : null;
            settings.WorkHoursByDay = set && request.ByDay is not null ? JsonSerializer.Serialize(request.ByDay) : null;
            // One time zone for my week and my hours: the latest one I saved from.
            if (set)
            {
                settings.WorkPlanTimeZone = request.TimeZone;
            }
            else if (settings.WorkPlan is null)
            {
                settings.WorkPlanTimeZone = null;
            }

            await db.SaveChangesAsync(ct);
        }, ct);
        return await MyPresence.LoadAsync(db, currentUser, presence, ct);
    }
}

public sealed class SetWorkPlanHandler(BlueChatDbContext db, ICurrentUser currentUser, PresenceService presence) : IRequestHandler<SetWorkPlan, MyPresenceDto>
{
    public async Task<MyPresenceDto> Handle(SetWorkPlan request, CancellationToken ct)
    {
        await presence.ChangeAsync(async () =>
        {
            var settings = await presence.SettingsForUpdateAsync(ct);
            // A week with no place at all is no plan.
            var plan = request.Days is { } days && days.Any(day => day is not null) ? days : null;
            settings.WorkPlan = plan is null ? null : PresenceRules.WritePlan(plan);
            settings.WorkPlanTimeZone = plan is not null ? request.TimeZone : settings.WorkDays is null ? null : settings.WorkPlanTimeZone;
            if (request.ShareLocation is { } share)
            {
                settings.HideWorkLocation = !share;
            }

            await db.SaveChangesAsync(ct);
        }, ct);
        return await MyPresence.LoadAsync(db, currentUser, presence, ct);
    }
}

public sealed class SetWorkLocationHandler(BlueChatDbContext db, ICurrentUser currentUser, PresenceService presence, TimeProvider clock)
    : IRequestHandler<SetWorkLocation, MyPresenceDto>
{
    public async Task<MyPresenceDto> Handle(SetWorkLocation request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (request.Location is not null && (request.Until is not { } until || until <= now || until > now.AddHours(24)))
        {
            throw AppException.BadRequest("presence_until_invalid");
        }

        await presence.ChangeAsync(async () =>
        {
            var settings = await presence.SettingsForUpdateAsync(ct);
            settings.WorkLocation = request.Location;
            settings.WorkLocationUntil = request.Location is null ? null : request.Until;
            await db.SaveChangesAsync(ct);
        }, ct);
        return await MyPresence.LoadAsync(db, currentUser, presence, ct);
    }
}

public sealed class SetOutOfOfficeHandler(BlueChatDbContext db, ICurrentUser currentUser, PresenceService presence) : IRequestHandler<SetOutOfOffice, MyPresenceDto>
{
    public async Task<MyPresenceDto> Handle(SetOutOfOffice request, CancellationToken ct)
    {
        await presence.ChangeAsync(async () =>
        {
            var settings = await presence.SettingsForUpdateAsync(ct);
            settings.OutOfOfficeStart = request.Start;
            settings.OutOfOfficeEnd = request.End;
            settings.OutOfOfficeMessage = string.IsNullOrWhiteSpace(request.Message) ? null : request.Message.Trim();
            await db.SaveChangesAsync(ct);
        }, ct);
        return await MyPresence.LoadAsync(db, currentUser, presence, ct);
    }
}

public sealed class SetPriorityAccessHandler(BlueChatDbContext db, ICurrentUser currentUser, PresenceService presence) : IRequestHandler<SetPriorityAccess, MyPresenceDto>
{
    public async Task<MyPresenceDto> Handle(SetPriorityAccess request, CancellationToken ct)
    {
        var ids = request.UserIds.Where(id => id != currentUser.UserId).Distinct().ToList();
        if (await db.Users.CountAsync(user => ids.Contains(user.Id) && user.Status == UserStatus.Active, ct) != ids.Count)
        {
            throw AppException.BadRequest("user_not_found");
        }

        var settings = await presence.SettingsForUpdateAsync(ct);
        settings.PriorityAccess = JsonSerializer.Serialize(ids);
        await db.SaveChangesAsync(ct);
        return await MyPresence.LoadAsync(db, currentUser, presence, ct);
    }
}

/// <summary>
/// Presence as Microsoft Graph's presence resource names it, for change notifications (D90): availability (Available, Busy,
/// DoNotDisturb, BeRightBack, Away, Offline — the same names as ours) and activity (InACall, InAMeeting, Presenting while they show,
/// OutOfOffice while away or offline during out of office, otherwise the availability's own name).
/// </summary>
public static class PresenceGraph
{
    public const string OutOfOffice = "OutOfOffice";

    public static string Of(PresenceDto presence)
    {
        var availability = presence.Availability.ToString();
        var activity = presence.Activity
            ?? (presence.OutOfOffice && presence.Availability is PresenceAvailability.Away or PresenceAvailability.Offline ? OutOfOffice : availability);
        return availability + "/" + activity;
    }

    public static (string Availability, string Activity) Parse(string shown)
    {
        var at = shown.IndexOf('/', StringComparison.Ordinal);
        return (shown[..at], shown[(at + 1)..]);
    }

    /// <summary>What each of these people of the organisation (in the current tenant's view) shows now, as "availability/activity".</summary>
    public static async Task<Dictionary<Guid, string>> SnapshotAsync(BlueChatDbContext db, PresenceStore store, Guid tenantId, IReadOnlyCollection<Guid> ids,
        DateTimeOffset now, CancellationToken ct)
    {
        var people = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id) && u.ExternalTenantId == null).Select(u => u.Id).ToListAsync(ct);
        var settings = await db.PresenceSettings.AsNoTracking().Where(s => people.Contains(s.UserId)).ToDictionaryAsync(s => s.UserId, ct);
        var activities = await PresenceActivities.OfAsync(db, people, now, ct);
        var result = new Dictionary<Guid, string>();
        foreach (var id in people)
        {
            result[id] = Of(PresenceRules.ToDto(id, settings.GetValueOrDefault(id), await store.DevicesAsync(tenantId, id, now), now,
                activities.GetValueOrDefault(id)));
        }

        return result;
    }
}
