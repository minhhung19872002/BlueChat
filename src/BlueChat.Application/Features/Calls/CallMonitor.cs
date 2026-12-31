using System.Text;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Calls;

/// <summary>Which calls an administrator looks at (T-1039); every part narrows the list.</summary>
/// <param name="UserId">Only those this person was in.</param>
/// <param name="Issue">audio, video or any: only those with a poor minute of that kind.</param>
/// <param name="Kind">call or meeting.</param>
/// <param name="MeetingId">The meeting's own 12 digits, spaces allowed.</param>
public sealed record MonitoredCallsFilter(Guid? UserId = null, string? Issue = null, string? Kind = null, string? MeetingId = null,
    DateTimeOffset? From = null, DateTimeOffset? To = null);

/// <summary>
/// Meetings and calls across the organisation (T-1039), after Microsoft Learn "Monitor and troubleshoot Teams meetings and calls from the Teams
/// admin center" (learn.microsoft.com/microsoftteams/monitor-troubleshoot-teams-meetings-calls, updated 2026-08-26, read 2026-12-31): those in
/// progress, and those completed in the last 30 days. A meeting is named by its ID, never by its title.
/// </summary>
public sealed record GetMonitoredCalls(bool InProgress, MonitoredCallsFilter Filter, DateTimeOffset? Before = null, int Limit = 50) : IRequest<MonitoredCallsDto>;

/// <summary>"The Export button downloads all completed meetings in the 30-day period", as CSV, with the same filters.</summary>
public sealed record ExportMonitoredCalls(MonitoredCallsFilter Filter) : IRequest<string>;

public sealed record GetMonitoredCall(Guid CallId) : IRequest<MonitoredCallDetailDto>;

/// <param name="People">In progress: in it now. Completed: everyone who was in it.</param>
public sealed record MonitoredCallDto(Guid CallId, bool Meeting, string? MeetingId, bool Video, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, int People,
    int AudioPoorMinutes, int VideoPoorMinutes);

/// <summary>Completed calls of the last days, and how many of them had a poor minute.</summary>
public sealed record MonitoredShareDto(int Days, int Calls, int WithIssues);

public sealed record MonitoredCallsDto(IReadOnlyList<MonitoredCallDto> Calls, DateTimeOffset? Next, IReadOnlyList<MonitoredShareDto> Shares);

/// <summary>One person of the call: the times they were in it, their poor minutes and what made them poor.</summary>
/// <param name="Causes">Minutes over each threshold (docs/00 D53): delay, loss, jitter, video.</param>
public sealed record MonitoredPersonDto(Guid UserId, string DisplayName, bool Guest, IReadOnlyList<AttendanceStretchDto> Stretches, int Minutes,
    int AudioPoorMinutes, int VideoPoorMinutes, IReadOnlyDictionary<string, int> Causes);

public sealed record MonitoredCallDetailDto(MonitoredCallDto Call, IReadOnlyList<MonitoredPersonDto> People);

public sealed class MonitoredCallsFilterValidator : AbstractValidator<MonitoredCallsFilter>
{
    public MonitoredCallsFilterValidator()
    {
        RuleFor(f => f.Issue).Must(v => v is null or "audio" or "video" or "any");
        RuleFor(f => f.Kind).Must(v => v is null or "call" or "meeting");
        RuleFor(f => f.MeetingId).MaximumLength(30);
    }
}

public sealed class GetMonitoredCallsValidator : AbstractValidator<GetMonitoredCalls>
{
    public GetMonitoredCallsValidator()
    {
        RuleFor(r => r.Limit).InclusiveBetween(1, 100);
        RuleFor(r => r.Filter).SetValidator(new MonitoredCallsFilterValidator());
    }
}

public sealed class ExportMonitoredCallsValidator : AbstractValidator<ExportMonitoredCalls>
{
    public ExportMonitoredCallsValidator() => RuleFor(r => r.Filter).SetValidator(new MonitoredCallsFilterValidator());
}

/// <summary>What the list, the file and one call have in common.</summary>
internal static class MonitoredCalls
{
    public const int Days = 30;

    /// <summary>Calls somebody answered and rooms somebody entered; a call nobody took has nothing to look into.</summary>
    public static IQueryable<Call> Completed(BlueChatDbContext db, DateTimeOffset now) =>
        db.Calls.AsNoTracking().Where(c => c.State == CallState.Ended && c.AnsweredAt != null && c.CreatedAt >= now.AddDays(-Days));

    public static IQueryable<Call> Matching(this IQueryable<Call> calls, BlueChatDbContext db, MonitoredCallsFilter filter)
    {
        if (filter.UserId is { } person)
        {
            calls = calls.Where(c => db.CallParticipants.Any(p => p.CallId == c.Id && p.UserId == person && p.JoinedAt != null));
        }

        if (filter.Kind is { } kind)
        {
            var meeting = kind == "meeting";
            calls = calls.Where(c => db.Conversations.Any(v => v.Id == c.ConversationId && v.Type == ConversationType.Meeting) == meeting);
        }

        if (!string.IsNullOrWhiteSpace(filter.MeetingId))
        {
            var code = string.Concat(filter.MeetingId.Where(char.IsAsciiDigit));
            calls = calls.Where(c => db.Meetings.Any(m => m.ConversationId == c.ConversationId && m.JoinCode == code));
        }

        if (filter.From is { } from)
        {
            calls = calls.Where(c => c.CreatedAt >= from);
        }

        if (filter.To is { } to)
        {
            calls = calls.Where(c => c.CreatedAt < to);
        }

        return filter.Issue switch
        {
            "audio" => calls.Where(c => db.CallQualityReports.Any(r => r.CallId == c.Id && r.Quality == StreamQuality.Poor)),
            "video" => calls.Where(c => db.CallQualityReports.Any(r => r.CallId == c.Id && r.VideoQuality == StreamQuality.Poor)),
            "any" => calls.WithIssues(db),
            _ => calls,
        };
    }

    public static IQueryable<Call> WithIssues(this IQueryable<Call> calls, BlueChatDbContext db) =>
        calls.Where(c => db.CallQualityReports.Any(r => r.CallId == c.Id && (r.Quality == StreamQuality.Poor || r.VideoQuality == StreamQuality.Poor)));

    public static IQueryable<MonitoredCallDto> Rows(this IQueryable<Call> calls, BlueChatDbContext db) => calls.Select(c => new MonitoredCallDto(c.Id,
        db.Conversations.Any(v => v.Id == c.ConversationId && v.Type == ConversationType.Meeting),
        db.Meetings.Where(m => m.ConversationId == c.ConversationId).Select(m => m.JoinCode).FirstOrDefault(), c.Video, c.CreatedAt, c.EndedAt,
        c.State == CallState.Ended ? db.CallParticipants.Count(p => p.CallId == c.Id && p.JoinedAt != null)
            : db.CallAttendance.Where(a => a.CallId == c.Id && a.LeftAt == null).Select(a => a.UserId).Distinct().Count(),
        db.CallQualityReports.Count(r => r.CallId == c.Id && r.Quality == StreamQuality.Poor),
        db.CallQualityReports.Count(r => r.CallId == c.Id && r.VideoQuality == StreamQuality.Poor)));
}

public sealed class GetMonitoredCallsHandler(BlueChatDbContext db, TimeProvider clock) : IRequestHandler<GetMonitoredCalls, MonitoredCallsDto>
{
    public async Task<MonitoredCallsDto> Handle(GetMonitoredCalls request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var source = request.InProgress ? db.Calls.AsNoTracking().Where(c => c.State == CallState.Active) : MonitoredCalls.Completed(db, now);
        var matching = source.Matching(db, request.Filter);
        if (request.Before is { } before)
        {
            matching = matching.Where(c => c.CreatedAt < before);
        }

        var rows = await matching.OrderByDescending(c => c.CreatedAt).Take(request.Limit + 1).Rows(db).ToListAsync(ct);
        var shown = rows.OrderByDescending(r => r.StartedAt).Take(request.Limit).ToList();

        // "a 7- and 30-day ratio of meetings with and without issues": of the person looked at, or of everyone.
        var shares = new List<MonitoredShareDto>();
        if (!request.InProgress && request.Before is null)
        {
            foreach (var days in new[] { 7, MonitoredCalls.Days })
            {
                var period = MonitoredCalls.Completed(db, now).Where(c => c.CreatedAt >= now.AddDays(-days)).Matching(db, new MonitoredCallsFilter(request.Filter.UserId));
                shares.Add(new MonitoredShareDto(days, await period.CountAsync(ct), await period.WithIssues(db).CountAsync(ct)));
            }
        }

        return new MonitoredCallsDto(shown, rows.Count > request.Limit ? shown[^1].StartedAt : null, shares);
    }
}

public sealed class ExportMonitoredCallsHandler(BlueChatDbContext db, TimeProvider clock) : IRequestHandler<ExportMonitoredCalls, string>
{
    public async Task<string> Handle(ExportMonitoredCalls request, CancellationToken ct)
    {
        var csv = new StringBuilder("call_id,type,meeting_id,started,ended,people,audio_poor_minutes,video_poor_minutes\r\n");
        await foreach (var row in MonitoredCalls.Completed(db, clock.GetUtcNow()).Matching(db, request.Filter).OrderByDescending(c => c.CreatedAt).Rows(db)
                           .AsAsyncEnumerable().WithCancellation(ct))
        {
            csv.Append(row.CallId).Append(',').Append(row.Meeting ? "meeting" : "call").Append(',').Append(CsvCells.Text(row.MeetingId)).Append(',')
                .Append(CsvCells.Time(row.StartedAt)).Append(',').Append(CsvCells.Time(row.EndedAt)).Append(',').Append(row.People).Append(',')
                .Append(row.AudioPoorMinutes).Append(',').Append(row.VideoPoorMinutes).Append("\r\n");
        }

        return csv.ToString();
    }
}

public sealed class GetMonitoredCallHandler(BlueChatDbContext db, TimeProvider clock) : IRequestHandler<GetMonitoredCall, MonitoredCallDetailDto>
{
    public async Task<MonitoredCallDetailDto> Handle(GetMonitoredCall request, CancellationToken ct)
    {
        var since = clock.GetUtcNow().AddDays(-MonitoredCalls.Days);
        var call = await db.Calls.AsNoTracking().Where(c => c.Id == request.CallId && (c.State == CallState.Active || (c.State == CallState.Ended && c.CreatedAt >= since)))
            .Rows(db).FirstOrDefaultAsync(ct) ?? throw AppException.NotFound("call_not_found");
        var people = await db.CallParticipants.AsNoTracking().Where(p => p.CallId == request.CallId && p.JoinedAt != null)
            .Select(p => new { p.UserId, p.GuestName, p.JoinedAt, Name = db.Users.Where(u => u.Id == p.UserId).Select(u => u.DisplayName).FirstOrDefault() }).ToListAsync(ct);
        var stretches = (await db.CallAttendance.AsNoTracking().Where(a => a.CallId == request.CallId).OrderBy(a => a.JoinedAt)
            .Select(a => new { a.UserId, a.JoinedAt, a.LeftAt }).ToListAsync(ct)).ToLookup(a => a.UserId, a => new AttendanceStretchDto(a.JoinedAt, a.LeftAt));
        var minutes = (await db.CallQualityReports.AsNoTracking().Where(r => r.CallId == request.CallId)
            .Select(r => new { r.UserId, r.Quality, r.VideoQuality, r.RttMsAvg, r.LossUpAvg, r.LossDownAvg, r.JitterMsAvg }).ToListAsync(ct)).ToLookup(r => r.UserId);
        return new MonitoredCallDetailDto(call, people.Select(p =>
        {
            var mine = minutes[p.UserId].ToList();
            var poor = mine.Where(r => r.Quality == StreamQuality.Poor).ToList();
            var video = mine.Count(r => r.VideoQuality == StreamQuality.Poor);
            var causes = new Dictionary<string, int>
            {
                ["delay"] = poor.Count(r => r.RttMsAvg > CallQualityRules.PoorRttMs),
                ["loss"] = poor.Count(r => Math.Max(r.LossUpAvg ?? 0, r.LossDownAvg ?? 0) > CallQualityRules.PoorLoss),
                ["jitter"] = poor.Count(r => r.JitterMsAvg > CallQualityRules.PoorJitterMs),
                ["video"] = video,
            };
            // The node tells who is in every few seconds: someone in for less has only the time they came.
            var times = stretches[p.UserId].ToList();
            return new MonitoredPersonDto(p.UserId, p.GuestName ?? p.Name ?? "", p.GuestName is not null,
                times.Count > 0 ? times : [new AttendanceStretchDto(p.JoinedAt!.Value, call.EndedAt)], mine.Count, poor.Count, video,
                causes.Where(c => c.Value > 0).ToDictionary(c => c.Key, c => c.Value));
        }).OrderByDescending(p => p.AudioPoorMinutes + p.VideoPoorMinutes).ThenBy(p => p.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList());
    }
}
