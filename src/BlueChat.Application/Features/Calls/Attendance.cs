using System.Globalization;
using System.Text;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Calls;

/// <summary>One stretch in the room.</summary>
public sealed record AttendanceStretchDto(DateTimeOffset JoinedAt, DateTimeOffset? LeftAt);

/// <summary>One person in an attendance report (T-176): when they first came, last left, how long in all, their role.
/// An event whose organiser's events policy shows identities only (T-667) leaves the times, the duration and the role out (null, 0, none).</summary>
/// <remarks>Someone who turned "Identify me in attendance reports" off (T-705) comes with <c>Hidden</c>, no name and no email.</remarks>
public sealed record AttendeeDto(Guid UserId, string DisplayName, string? Email, CallRole? Role, DateTimeOffset? FirstJoin, DateTimeOffset? LastLeave,
    int Seconds, IReadOnlyList<AttendanceStretchDto> Stretches, bool Hidden = false, IReadOnlyList<BreakoutVisitDto>? Rooms = null,
    /// <summary>"The consent choice for each participant is included in the attendance report." (T-769): Yes, No, or never asked (null).</summary>
    bool? RecordingConsent = null);

/// <summary>A time someone was in one of the meeting's breakout rooms (T-716; Microsoft Support "Manage breakout rooms in Microsoft Teams",
/// read 2026-12-16: "Learn which breakout room each person has joined, when they entered it, and when they left."; "Attendance reports don't
/// include data from deleted breakout rooms.").</summary>
public sealed record BreakoutVisitDto(string Room, DateTimeOffset JoinedAt, DateTimeOffset? LeftAt);

/// <summary>The attendance of one meeting room (one call of the meeting's chat).</summary>
public sealed record AttendanceReportDto(Guid CallId, Guid MeetingId, string Title, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, IReadOnlyList<AttendeeDto> People,
    bool IdentityOnly = false);

/// <summary>A meeting's rooms, newest first (a recurring meeting has one per time it met), to pick a report.</summary>
public sealed record MeetingRoomDto(Guid CallId, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, int People);

public sealed record GetAttendance(Guid CallId) : IRequest<AttendanceReportDto>;

public sealed record GetMeetingRooms(Guid MeetingId) : IRequest<IReadOnlyList<MeetingRoomDto>>;

public sealed class GetAttendanceValidator : AbstractValidator<GetAttendance>
{
    public GetAttendanceValidator() => RuleFor(r => r.CallId).NotEmpty();
}

public sealed class GetMeetingRoomsValidator : AbstractValidator<GetMeetingRooms>
{
    public GetMeetingRoomsValidator() => RuleFor(r => r.MeetingId).NotEmpty();
}

/// <summary>Attendance reports are the organiser's (as in Teams): a meeting's call, read by its organiser only.</summary>
public sealed class GetAttendanceHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access, MeetingRooms rooms, TimeProvider clock,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies)
    : IRequestHandler<GetAttendance, AttendanceReportDto>
{
    public async Task<AttendanceReportDto> Handle(GetAttendance request, CancellationToken ct)
    {
        var call = await access.RequireAsync(request.CallId, ct);
        var meeting = await rooms.ForChatAsync(call.ConversationId, ct) ?? throw AppException.NotFound("meeting_not_found");
        if (!BlueChat.Application.Features.Meetings.Organizers.Includes(meeting, currentUser.UserId))
        {
            throw AppException.Forbidden("meeting_organizer_only");
        }

        if (!await BlueChat.Application.Features.Meetings.MeetingOptionsDto.AttendanceReportAsync(policies, meeting, ct))
        {
            throw AppException.Forbidden("attendance_report_off");
        }

        var stretches = await db.CallAttendance.AsNoTracking().Where(a => a.CallId == call.Id).OrderBy(a => a.JoinedAt).ToListAsync(ct);
        var ids = stretches.Select(s => s.UserId).Distinct().ToList();
        var users = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, ct);
        var participants = await db.CallParticipants.AsNoTracking().Where(p => p.CallId == call.Id && ids.Contains(p.UserId))
            .ToDictionaryAsync(p => p.UserId, p => new { p.Role, p.GuestName, p.RecordingConsent }, ct);
        var now = clock.GetUtcNow();
        var people = stretches.GroupBy(s => s.UserId).Select(g =>
        {
            var list = g.OrderBy(s => s.JoinedAt).ToList();
            var seconds = (int)list.Sum(s => ((s.LeftAt ?? call.EndedAt ?? now) - s.JoinedAt).TotalSeconds);
            var user = users.GetValueOrDefault(g.Key);
            var participant = participants.GetValueOrDefault(g.Key);
            // An anonymous guest (T-178) by the name they gave.
            return new AttendeeDto(g.Key, user?.DisplayName ?? participant?.GuestName ?? "", user?.Email, participant?.Role, list[0].JoinedAt,
                list.All(s => s.LeftAt is not null) ? list.Max(s => s.LeftAt) : null, Math.Max(0, seconds),
                list.Select(s => new AttendanceStretchDto(s.JoinedAt, s.LeftAt)).ToList(), RecordingConsent: participant?.RecordingConsent);
        }).OrderBy(p => p.FirstJoin).ToList();
        // Their breakout rooms (T-716): the rooms' calls while this one ran; deleted rooms are gone from the query.
        var roomRows = await (from room in db.BreakoutRooms.AsNoTracking()
                              where room.MeetingId == meeting.Id
                              join roomMeeting in db.Meetings.AsNoTracking() on room.RoomMeetingId equals roomMeeting.Id
                              select new { room.Name, roomMeeting.ConversationId }).ToListAsync(ct);
        if (roomRows.Count > 0)
        {
            var end = call.EndedAt ?? now;
            var roomChats = roomRows.Select(r => r.ConversationId).ToList();
            var roomCalls = await db.Calls.AsNoTracking().Where(c => roomChats.Contains(c.ConversationId) && c.CreatedAt >= call.CreatedAt && c.CreatedAt <= end)
                .Select(c => new { c.Id, c.ConversationId }).ToListAsync(ct);
            var roomOf = roomCalls.ToDictionary(c => c.Id, c => roomRows.First(r => r.ConversationId == c.ConversationId).Name);
            var callIds = roomOf.Keys.ToList();
            var inRooms = await db.CallAttendance.AsNoTracking().Where(a => callIds.Contains(a.CallId) && ids.Contains(a.UserId)).OrderBy(a => a.JoinedAt).ToListAsync(ct);
            var visits = inRooms.GroupBy(a => a.UserId).ToDictionary(g => g.Key,
                g => (IReadOnlyList<BreakoutVisitDto>)g.Select(a => new BreakoutVisitDto(roomOf[a.CallId], a.JoinedAt, a.LeftAt)).ToList());
            people = people.Select(p => visits.TryGetValue(p.UserId, out var v) ? p with { Rooms = v } : p).ToList();
        }

        // People who don't want to be identified in attendance reports (T-705): their attendance counts, without who they are. Their own
        // meeting policy's "Include attendees in the report" (T-800) says whether that is theirs to choose, and what holds until they do.
        var settings = (await db.UserSettings.AsNoTracking().Where(s => ids.Contains(s.UserId)).Select(s => new { s.UserId, s.Settings }).ToListAsync(ct))
            .ToDictionary(s => s.UserId, s => System.Text.Json.JsonSerializer.Deserialize<BlueChat.Application.Features.Me.UserSettingsDto>(s.Settings,
                BlueChat.Application.Features.Me.UserSettingsDto.Json)!.IdentifyInAttendance);
        var hidden = new HashSet<Guid>();
        foreach (var person in people.Select(p => p.UserId).Distinct())
        {
            var chosen = settings.GetValueOrDefault(person);
            var identified = (await policies.MeetingAsync(person, ct)).AllowTrackingInReport switch
            {
                BlueChat.Infrastructure.Policies.AttendanceTracking.Always => true,
                BlueChat.Infrastructure.Policies.AttendanceTracking.Never => false,
                BlueChat.Infrastructure.Policies.AttendanceTracking.DisabledUserOverride => chosen == true,
                _ => chosen != false,
            };
            if (!identified)
            {
                hidden.Add(person);
            }
        }

        people = people.Select(p => hidden.Contains(p.UserId) ? p with { UserId = Guid.NewGuid(), DisplayName = "", Email = null, Hidden = true } : p).ToList();
        // Identities only (T-667): a webinar's or town hall's organiser whose events policy says so sees who came, by name.
        // "Only show who attended" (T-801): other meetings follow the organiser's meeting policy.
        var identityOnly = meeting.Type is MeetingType.Webinar or MeetingType.TownHall
            ? (await policies.EventsAsync(meeting.OrganizerId, ct)).InfoShownInReportMode == BlueChat.Infrastructure.Policies.ReportInfo.IdentityOnly
            : (await policies.MeetingAsync(meeting.OrganizerId, ct)).InfoShownInReportMode == BlueChat.Infrastructure.Policies.ReportInfo.IdentityOnly;
        if (identityOnly)
        {
            people = people.Select(p => p with { Role = null, FirstJoin = null, LastLeave = null, Seconds = 0, Stretches = [], Rooms = null })
                .OrderBy(p => p.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        return new AttendanceReportDto(call.Id, meeting.Id, meeting.Title, call.CreatedAt, call.EndedAt, people, identityOnly);
    }

    /// <summary>
    /// The report as CSV (RFC 4180, UTF-8 with a byte order mark so spreadsheets read Vietnamese names): one row per person,
    /// times in UTC (ISO 8601), duration in seconds.
    /// </summary>
    public static string Csv(AttendanceReportDto report)
    {
        static string NameOf(AttendeeDto p) => p.Hidden ? "(identity hidden)" : p.DisplayName;
        var csv = new StringBuilder("﻿");
        if (report.IdentityOnly)
        {
            csv.Append("Name,Email\r\n");
            foreach (var p in report.People)
            {
                csv.Append(CsvCells.Text(NameOf(p))).Append(',').Append(CsvCells.Text(p.Email)).Append("\r\n");
            }

            return csv.ToString();
        }

        // Breakout rooms (T-716): "To reference breakout room data later, download the attendance report in CSV format."
        var rooms = report.People.Any(p => p.Rooms is { Count: > 0 });
        // Recording consent (T-769), when anyone was asked.
        var consent = report.People.Any(p => p.RecordingConsent is not null);
        csv.Append("Name,Email,Role,First join,Last leave,Duration (s)").Append(rooms ? ",Breakout rooms" : "").Append(consent ? ",Recording consent\r\n" : "\r\n");
        foreach (var p in report.People)
        {
            csv.Append(CsvCells.Text(NameOf(p))).Append(',').Append(CsvCells.Text(p.Email)).Append(',').Append(p.Role?.ToString() ?? "")
                .Append(',').Append(CsvCells.Time(p.FirstJoin)).Append(',').Append(CsvCells.Time(p.LastLeave)).Append(',')
                .Append(p.Seconds.ToString(CultureInfo.InvariantCulture));
            if (rooms)
            {
                csv.Append(',').Append(CsvCells.Text(string.Join("; ", (p.Rooms ?? []).Select(v => $"{v.Room} {CsvCells.Time(v.JoinedAt)}/{CsvCells.Time(v.LeftAt)}"))));
            }

            if (consent)
            {
                csv.Append(',').Append(p.RecordingConsent switch { true => "Yes", false => "No", null => "" });
            }

            csv.Append("\r\n");
        }

        return csv.ToString();
    }
}

public sealed class GetMeetingRoomsHandler(BlueChatDbContext db, ICurrentUser currentUser, BlueChat.Infrastructure.Policies.IPolicyResolver policies) : IRequestHandler<GetMeetingRooms, IReadOnlyList<MeetingRoomDto>>
{
    public async Task<IReadOnlyList<MeetingRoomDto>> Handle(GetMeetingRooms request, CancellationToken ct)
    {
        var meeting = await db.Meetings.AsNoTracking().FirstOrDefaultAsync(m => m.Id == request.MeetingId, ct) ?? throw AppException.NotFound("meeting_not_found");
        if (!BlueChat.Application.Features.Meetings.Organizers.Includes(meeting, currentUser.UserId))
        {
            throw AppException.Forbidden("meeting_organizer_only");
        }

        if (!await BlueChat.Application.Features.Meetings.MeetingOptionsDto.AttendanceReportAsync(policies, meeting, ct))
        {
            throw AppException.Forbidden("attendance_report_off");
        }

        return await db.Calls.AsNoTracking().Where(c => c.ConversationId == meeting.ConversationId).OrderByDescending(c => c.CreatedAt).Take(100)
            .Select(c => new MeetingRoomDto(c.Id, c.CreatedAt, c.EndedAt, db.CallAttendance.Where(a => a.CallId == c.Id).Select(a => a.UserId).Distinct().Count()))
            .ToListAsync(ct);
    }
}
