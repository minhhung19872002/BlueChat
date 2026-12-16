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
    int Seconds, IReadOnlyList<AttendanceStretchDto> Stretches, bool Hidden = false);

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
            .ToDictionaryAsync(p => p.UserId, p => new { p.Role, p.GuestName }, ct);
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
                list.Select(s => new AttendanceStretchDto(s.JoinedAt, s.LeftAt)).ToList());
        }).OrderBy(p => p.FirstJoin).ToList();
        // People who don't want to be identified in attendance reports (T-705): their attendance counts, without who they are.
        var settings = await db.UserSettings.AsNoTracking().Where(s => ids.Contains(s.UserId)).Select(s => new { s.UserId, s.Settings }).ToListAsync(ct);
        var hidden = settings.Where(s => !System.Text.Json.JsonSerializer.Deserialize<BlueChat.Application.Features.Me.UserSettingsDto>(s.Settings,
            BlueChat.Application.Features.Me.UserSettingsDto.Json)!.IdentifyInAttendance).Select(s => s.UserId).ToHashSet();
        people = people.Select(p => hidden.Contains(p.UserId) ? p with { UserId = Guid.NewGuid(), DisplayName = "", Email = null, Hidden = true } : p).ToList();
        // Identities only (T-667): a webinar's or town hall's organiser whose events policy says so sees who came, by name.
        var identityOnly = meeting.Type is MeetingType.Webinar or MeetingType.TownHall
            && (await policies.EventsAsync(meeting.OrganizerId, ct)).InfoShownInReportMode == BlueChat.Infrastructure.Policies.ReportInfo.IdentityOnly;
        if (identityOnly)
        {
            people = people.Select(p => p with { Role = null, FirstJoin = null, LastLeave = null, Seconds = 0, Stretches = [] })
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

        csv.Append("Name,Email,Role,First join,Last leave,Duration (s)\r\n");
        foreach (var p in report.People)
        {
            csv.Append(CsvCells.Text(NameOf(p))).Append(',').Append(CsvCells.Text(p.Email)).Append(',').Append(p.Role?.ToString() ?? "")
                .Append(',').Append(CsvCells.Time(p.FirstJoin)).Append(',').Append(CsvCells.Time(p.LastLeave)).Append(',')
                .Append(p.Seconds.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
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
