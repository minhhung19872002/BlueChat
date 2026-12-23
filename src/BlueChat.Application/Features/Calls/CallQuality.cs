using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Tenancy;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Calls;

/// <summary>About a minute of one person's connection to a call, from their browser's getStats (spec §6.8, T-242).</summary>
public sealed record ReportCallQuality(Guid CallId, DateTimeOffset From, DateTimeOffset To, int AudioPackets, double? RttMsAvg, double? RttMsMax,
    double? LossUpAvg, double? LossDownAvg, double? JitterMsAvg, string? Connection, int VideoPackets = 0, double? VideoFrameLossAvg = null,
    double? VideoLossAvg = null, string? ClientAddress = null, string? Network = null,
    int? VideoFreezes = null, double? VideoFreezeMs = null) : IRequest;

/// <summary>
/// How a report is classified (docs/00 D53), after Microsoft Learn "Stream Classification in Call Quality Dashboard"
/// (learn.microsoft.com/microsoftteams/stream-classification-in-call-quality-dashboard, updated 2026-06-18, read 2026-12-06):
/// audio is poor when "Packet Utilization is &gt; 500 packets" and any of Round Trip &gt; 500 ms, Packet Loss Rate &gt; 0.1,
/// Jitter &gt; 30 ms; with fewer packets it is unclassified ("packet utilization was too low"). Video (same page, "Video
/// Classifier"): with more than 500 packets, "the first available metric" of Video Local Frame Loss Percentage Avg &gt; 50 %,
/// Video Frame Rate Avg &lt; 7, Video Post FECPLR &gt; 0.15. The frame rate step is left out: BlueChat's video slots carry
/// cameras and shared screens in turn, and a still screen rightly runs below 7 frames a second (the page's screen-sharing
/// classifier judges received screens by frame loss alone). BlueChat sends no video FEC, so packet loss is the post-FEC rate.
/// </summary>
public static class CallQualityRules
{
    public const int MinPackets = 500;
    public const double PoorRttMs = 500;
    public const double PoorLoss = 0.1;
    public const double PoorJitterMs = 30;

    /// <summary>One person sends one report a minute; this caps a call's reports from one person (about five hours).</summary>
    public const int MaxReportsPerCallAndUser = 300;

    public const double PoorVideoFrameLoss = 0.5;
    public const double PoorVideoLoss = 0.15;

    public static StreamQuality ClassifyVideo(int videoPackets, double? frameLoss, double? packetLoss) =>
        videoPackets <= MinPackets ? StreamQuality.Unclassified
        : frameLoss is { } frames ? frames > PoorVideoFrameLoss ? StreamQuality.Poor : StreamQuality.Good
        : packetLoss is { } packets ? packets > PoorVideoLoss ? StreamQuality.Poor : StreamQuality.Good
        : StreamQuality.Unclassified;

    public static StreamQuality Classify(int audioPackets, double? rttMs, double? lossUp, double? lossDown, double? jitterMs) =>
        audioPackets <= MinPackets ? StreamQuality.Unclassified
        : (rttMs ?? 0) > PoorRttMs || Math.Max(lossUp ?? 0, lossDown ?? 0) > PoorLoss || (jitterMs ?? 0) > PoorJitterMs ? StreamQuality.Poor
        : StreamQuality.Good;
}

public sealed class ReportCallQualityValidator : AbstractValidator<ReportCallQuality>
{
    public ReportCallQualityValidator()
    {
        RuleFor(r => r).Must(r => r.To >= r.From && r.To - r.From <= TimeSpan.FromMinutes(10)).WithErrorCode("quality_report_invalid");
        RuleFor(r => r.AudioPackets).InclusiveBetween(0, 1_000_000);
        RuleFor(r => r.RttMsAvg).InclusiveBetween(0, 60_000);
        RuleFor(r => r.RttMsMax).InclusiveBetween(0, 60_000);
        RuleFor(r => r.LossUpAvg).InclusiveBetween(0, 1);
        RuleFor(r => r.LossDownAvg).InclusiveBetween(0, 1);
        RuleFor(r => r.JitterMsAvg).InclusiveBetween(0, 60_000);
        RuleFor(r => r.Connection).Must(c => c is null or "udp" or "tcp" or "relay").WithErrorCode("quality_report_invalid");
        RuleFor(r => r.VideoFreezes).InclusiveBetween(0, 100_000);
        RuleFor(r => r.VideoFreezeMs).InclusiveBetween(0, 600_000);
        RuleFor(r => r.Network).Must(n => n is null or "wired" or "wifi" or "mobile" or "vpn").WithErrorCode("quality_report_invalid");
        RuleFor(r => r.VideoPackets).InclusiveBetween(0, 10_000_000);
        RuleFor(r => r.VideoFrameLossAvg).InclusiveBetween(0, 1);
        RuleFor(r => r.VideoLossAvg).InclusiveBetween(0, 1);
    }
}

/// <summary>The same report from a guest without an account (T-242), by the pass they joined with.</summary>
public sealed record GuestReportCallQuality(string? Pass, ReportCallQuality Report) : IRequest;

public sealed class GuestReportCallQualityValidator : AbstractValidator<GuestReportCallQuality>
{
    public GuestReportCallQualityValidator() => RuleFor(r => r.Report).SetValidator(new ReportCallQualityValidator());
}

public sealed class GuestReportCallQualityHandler(BlueChatDbContext db, ITenantContext tenant, BlueChat.Infrastructure.Calls.GuestPasses passes, TimeProvider clock,
    BlueChat.Application.Features.Admin.NetworkSites sites, MediaNodes nodes)
    : IRequestHandler<GuestReportCallQuality>
{
    public async Task Handle(GuestReportCallQuality request, CancellationToken ct)
    {
        var pass = passes.Read(request.Pass) ?? throw AppException.NotFound("call_not_found");
        tenant.Set(pass.TenantId, null);
        // The pass's own meeting and a call of it the guest was let into.
        var inCall = await (from p in db.CallParticipants
                            join c in db.Calls on p.CallId equals c.Id
                            join m in db.Meetings on c.ConversationId equals m.ConversationId
                            where p.CallId == request.Report.CallId && p.UserId == pass.GuestId && p.GuestName != null && p.JoinedAt != null && m.Id == pass.MeetingId
                            select p.Id).AnyAsync(ct);
        if (!inCall)
        {
            throw AppException.NotFound("call_not_found");
        }

        await ReportCallQualityHandler.StoreAsync(db, clock, sites, nodes, pass.TenantId, request.Report, pass.GuestId, ct);
    }
}

public sealed class ReportCallQualityHandler(BlueChatDbContext db, ICurrentUser currentUser, ITenantContext tenant, TimeProvider clock,
    BlueChat.Application.Features.Admin.NetworkSites sites, MediaNodes nodes) : IRequestHandler<ReportCallQuality>
{
    public async Task Handle(ReportCallQuality request, CancellationToken ct)
    {
        // Only someone who was in the call reports on it.
        if (!await db.CallParticipants.AnyAsync(p => p.CallId == request.CallId && p.UserId == currentUser.UserId && p.JoinedAt != null, ct))
        {
            throw AppException.NotFound("call_not_found");
        }

        await StoreAsync(db, clock, sites, nodes, tenant.TenantId!.Value, request, currentUser.UserId, ct);
    }

    internal static async Task StoreAsync(BlueChatDbContext db, TimeProvider clock, BlueChat.Application.Features.Admin.NetworkSites sites, MediaNodes nodes,
        Guid tenantId, ReportCallQuality request, Guid userId, CancellationToken ct)
    {
        if (await db.CallQualityReports.CountAsync(r => r.CallId == request.CallId && r.UserId == userId, ct) >= CallQualityRules.MaxReportsPerCallAndUser)
        {
            return; // enough of this call from this person; more is dropped quietly
        }

        // Times come from the browser's clock: kept within the last day, so a wrong clock cannot place reports anywhere.
        var now = clock.GetUtcNow();
        var to = request.To > now || request.To < now.AddDays(-1) ? now : request.To;
        var from = to - (request.To - request.From);
        // The building of the address the report came from (docs/00 D53): browsers do not reveal their own address.
        var building = System.Net.IPAddress.TryParse(request.ClientAddress, out var address)
            ? BlueChat.Application.Features.Admin.BuildingData.Match(await sites.ForTenantAsync(tenantId, ct), address)
            : null;
        // The same minute as the media node saw it (T-242): what the person's audio looked like on arrival, whatever the browser says.
        (double LossAvg, double JitterMsAvg)? node = null;
        try
        {
            node = await nodes.UplinkAudioAsync(request.CallId, userId);
        }
        catch (Exception error) when (error is StackExchange.Redis.RedisException or TimeoutException)
        {
            // Valkey away: the browser's report stands alone.
        }

        db.CallQualityReports.Add(new CallQualityReport
        {
            NodeLossUpAvg = node?.LossAvg, NodeJitterUpMsAvg = node?.JitterMsAvg,
            CallId = request.CallId, UserId = userId, From = from, To = to, AudioPackets = request.AudioPackets, RttMsAvg = request.RttMsAvg,
            RttMsMax = request.RttMsMax, LossUpAvg = request.LossUpAvg, LossDownAvg = request.LossDownAvg, JitterMsAvg = request.JitterMsAvg,
            Connection = request.Connection, Network = request.Network,
            Quality = CallQualityRules.Classify(request.AudioPackets, request.RttMsAvg, request.LossUpAvg, request.LossDownAvg, request.JitterMsAvg),
            VideoPackets = request.VideoPackets, VideoFrameLossAvg = request.VideoFrameLossAvg, VideoLossAvg = request.VideoLossAvg,
            VideoQuality = CallQualityRules.ClassifyVideo(request.VideoPackets, request.VideoFrameLossAvg, request.VideoLossAvg),
            Building = building, NetworkRange = address is null ? null : NetworkRanges.Of(address), VideoFreezes = request.VideoFreezes, VideoFreezeMs = request.VideoFreezeMs,
        });
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>The range an address belongs to, wide enough not to point at one device: /24 for IPv4, /48 for IPv6 (P-CHAT-17).</summary>
public static class NetworkRanges
{
    public static string Of(System.Net.IPAddress address)
    {
        var plain = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        var bytes = plain.GetAddressBytes();
        var kept = bytes.Length == 4 ? 3 : 6;
        Array.Clear(bytes, kept, bytes.Length - kept);
        return $"{new System.Net.IPAddress(bytes)}/{kept * 8}";
    }
}

/// <summary>Audio minutes (<c>Poor</c>, <c>Unclassified</c>, <c>PoorShare</c> of the classified) and, apart, video minutes.</summary>
public sealed record CallQualityTotalsDto(int Calls, int Reports, int Poor, int Unclassified, double PoorShare, int VideoClassified = 0, int VideoPoor = 0,
    double VideoPoorShare = 0);

public sealed record CallQualityByConnectionDto(string Connection, int Reports, int Poor, double PoorShare);

/// <summary>Judged audio minutes by kind of network: wired, wifi, mobile, vpn or unknown (the browser did not tell).</summary>
public sealed record CallQualityByNetworkDto(string Network, int Reports, int Poor, double PoorShare);

/// <summary>Judged audio minutes from one building of the tenant's building data; Building null: from no known network.</summary>
public sealed record CallQualityByBuildingDto(string? Building, int Reports, int Poor, double PoorShare);

public sealed record CallQualityCallDto(Guid CallId, DateTimeOffset StartedAt, int People, int Reports, int Poor, double? RttMsMax, double? LossMax, double? JitterMsMax,
    int VideoPoor = 0, int VideoFreezes = 0, double VideoFreezeMs = 0);

/// <summary>One week (from Monday 00:00 UTC) of the period: audio minutes and poor ones, video apart (spec 10.2 "tổng hợp theo tuần").</summary>
public sealed record CallQualityWeekDto(DateTimeOffset WeekStart, int Calls, int Reports, int Poor, double PoorShare, int VideoClassified, int VideoPoor);

public sealed record CallQualitySummaryDto(CallQualityTotalsDto Totals, IReadOnlyList<CallQualityByConnectionDto> ByConnection, IReadOnlyList<CallQualityCallDto> WorstCalls,
    IReadOnlyList<CallQualityWeekDto>? ByWeek = null, IReadOnlyList<CallQualityByBuildingDto>? ByBuilding = null,
    IReadOnlyList<CallQualityByNetworkDto>? ByNetwork = null, CallRatingsDto? Ratings = null);

public sealed record CallQualityReportDto(Guid UserId, string DisplayName, DateTimeOffset From, DateTimeOffset To, StreamQuality Quality, int AudioPackets,
    double? RttMsAvg, double? RttMsMax, double? LossUpAvg, double? LossDownAvg, double? JitterMsAvg, string? Connection,
    StreamQuality VideoQuality = StreamQuality.Unclassified, int VideoPackets = 0, double? VideoFrameLossAvg = null, double? VideoLossAvg = null,
    string? Network = null, string? Building = null, int? VideoFreezes = null, double? VideoFreezeMs = null,
    double? NodeLossUpAvg = null, double? NodeJitterUpMsAvg = null);

/// <summary>The organisation's call quality over a period (T-242): totals, by connection type, the calls with most poor minutes.</summary>
public sealed record GetCallQualitySummary(DateTimeOffset From, DateTimeOffset To) : IRequest<CallQualitySummaryDto>;

/// <summary>Every report of one call, per person and minute.</summary>
public sealed record GetCallQualityOfCall(Guid CallId) : IRequest<IReadOnlyList<CallQualityReportDto>>;

internal sealed record QualityWeek(DateTimeOffset WeekStart, int Calls, int Reports, int Classified, int Poor, int VideoClassified, int VideoPoor);

public sealed class GetCallQualitySummaryHandler(BlueChatDbContext db) : IRequestHandler<GetCallQualitySummary, CallQualitySummaryDto>
{
    public async Task<CallQualitySummaryDto> Handle(GetCallQualitySummary request, CancellationToken ct)
    {
        if (request.To <= request.From || request.To - request.From > TimeSpan.FromDays(93))
        {
            throw AppException.BadRequest("report_period_invalid");
        }

        var reports = db.CallQualityReports.AsNoTracking().Where(r => r.From >= request.From && r.From < request.To);
        static double Share(int poor, int classified) => classified == 0 ? 0 : Math.Round((double)poor / classified, 4);
        var totals = await reports.GroupBy(_ => 1).Select(g => new
        {
            Calls = g.Select(r => r.CallId).Distinct().Count(), Reports = g.Count(),
            Poor = g.Count(r => r.Quality == StreamQuality.Poor), Unclassified = g.Count(r => r.Quality == StreamQuality.Unclassified),
            VideoClassified = g.Count(r => r.VideoQuality != StreamQuality.Unclassified), VideoPoor = g.Count(r => r.VideoQuality == StreamQuality.Poor),
        }).FirstOrDefaultAsync(ct);
        var byConnection = await reports.Where(r => r.Quality != StreamQuality.Unclassified).GroupBy(r => r.Connection ?? "unknown")
            .Select(g => new { g.Key, Reports = g.Count(), Poor = g.Count(r => r.Quality == StreamQuality.Poor) }).ToListAsync(ct);
        var byNetwork = await reports.Where(r => r.Quality != StreamQuality.Unclassified).GroupBy(r => r.Network ?? "unknown")
            .Select(g => new { g.Key, Reports = g.Count(), Poor = g.Count(r => r.Quality == StreamQuality.Poor) }).ToListAsync(ct);
        var byBuilding = await reports.Where(r => r.Quality != StreamQuality.Unclassified).GroupBy(r => r.Building)
            .Select(g => new { g.Key, Reports = g.Count(), Poor = g.Count(r => r.Quality == StreamQuality.Poor) }).ToListAsync(ct);
        var worst = await reports.GroupBy(r => r.CallId).Select(g => new
            {
                CallId = g.Key, People = g.Select(r => r.UserId).Distinct().Count(), Reports = g.Count(), Poor = g.Count(r => r.Quality == StreamQuality.Poor),
                RttMsMax = g.Max(r => r.RttMsMax), LossMax = g.Max(r => r.LossDownAvg > r.LossUpAvg ? r.LossDownAvg : r.LossUpAvg), JitterMsMax = g.Max(r => r.JitterMsAvg),
                VideoPoor = g.Count(r => r.VideoQuality == StreamQuality.Poor),
                VideoFreezes = g.Sum(r => r.VideoFreezes ?? 0), VideoFreezeMs = g.Sum(r => r.VideoFreezeMs ?? 0),
            })
            .Where(x => x.Poor > 0 || x.VideoPoor > 0 || x.VideoFreezes > 0).OrderByDescending(x => x.Poor).ThenByDescending(x => x.VideoPoor).ThenByDescending(x => x.RttMsMax).Take(50).ToListAsync(ct);
        // Weeks start on Monday 00:00 UTC (ISO 8601, PostgreSQL's date_trunc('week') in UTC). Grouped in the database: a period holds
        // one row per person and minute. Raw SQL, so the tenant and soft-delete filters are written out.
        var weeks = await db.Database.SqlQuery<QualityWeek>($"""
            SELECT date_trunc('week', "from", 'UTC') AS week_start, count(DISTINCT call_id)::int AS calls, count(*)::int AS reports,
                count(*) FILTER (WHERE quality <> 'Unclassified')::int AS classified, count(*) FILTER (WHERE quality = 'Poor')::int AS poor,
                count(*) FILTER (WHERE video_quality <> 'Unclassified')::int AS video_classified,
                count(*) FILTER (WHERE video_quality = 'Poor')::int AS video_poor
            FROM chat.call_quality_reports
            WHERE tenant_id = {db.CurrentTenantId} AND deleted_at IS NULL AND "from" >= {request.From} AND "from" < {request.To}
            GROUP BY 1 ORDER BY 1
            """).ToListAsync(ct);
        // "Rate My Call" (T-803): the period's answers and the latest verbatim feedback.
        var rated = db.CallRatings.AsNoTracking().Where(r => r.CreatedAt >= request.From && r.CreatedAt < request.To && r.Rating > 0);
        var ratedCount = await rated.CountAsync(ct);
        var poorRated = await rated.CountAsync(r => r.Rating <= 2, ct);
        var comments = await (from r in rated
                              join u in db.Users.AsNoTracking() on r.UserId equals u.Id into named
                              from u in named.DefaultIfEmpty()
                              where r.Comment != null
                              orderby r.CreatedAt descending
                              select new CallRatingCommentDto(r.CallId, r.UserId, u == null ? "" : u.DisplayName, r.Rating, r.Comment!, r.CreatedAt))
            .Take(50).ToListAsync(ct);
        var ids = worst.Select(w => w.CallId).ToList();
        var started = await db.Calls.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.CreatedAt, ct);
        var classified = (totals?.Reports ?? 0) - (totals?.Unclassified ?? 0);
        return new CallQualitySummaryDto(
            new CallQualityTotalsDto(totals?.Calls ?? 0, totals?.Reports ?? 0, totals?.Poor ?? 0, totals?.Unclassified ?? 0, Share(totals?.Poor ?? 0, classified),
                totals?.VideoClassified ?? 0, totals?.VideoPoor ?? 0, Share(totals?.VideoPoor ?? 0, totals?.VideoClassified ?? 0)),
            byConnection.OrderBy(c => c.Key).Select(c => new CallQualityByConnectionDto(c.Key, c.Reports, c.Poor, Share(c.Poor, c.Reports))).ToList(),
            worst.Select(w => new CallQualityCallDto(w.CallId, started.GetValueOrDefault(w.CallId), w.People, w.Reports, w.Poor, w.RttMsMax, w.LossMax, w.JitterMsMax,
                w.VideoPoor, w.VideoFreezes, w.VideoFreezeMs)).ToList(),
            weeks.Select(w => new CallQualityWeekDto(w.WeekStart, w.Calls, w.Reports, w.Poor, Share(w.Poor, w.Classified), w.VideoClassified, w.VideoPoor)).ToList(),
            byBuilding.OrderBy(b => b.Key == null).ThenBy(b => b.Key).Select(b => new CallQualityByBuildingDto(b.Key, b.Reports, b.Poor, Share(b.Poor, b.Reports))).ToList(),
            byNetwork.OrderBy(n => n.Key == "unknown").ThenBy(n => n.Key).Select(n => new CallQualityByNetworkDto(n.Key, n.Reports, n.Poor, Share(n.Poor, n.Reports))).ToList(),
            new CallRatingsDto(ratedCount, poorRated, Share(poorRated, ratedCount), comments));
    }
}

public sealed class GetCallQualityOfCallHandler(BlueChatDbContext db) : IRequestHandler<GetCallQualityOfCall, IReadOnlyList<CallQualityReportDto>>
{
    public async Task<IReadOnlyList<CallQualityReportDto>> Handle(GetCallQualityOfCall request, CancellationToken ct) =>
        await db.CallQualityReports.AsNoTracking().Where(r => r.CallId == request.CallId).OrderBy(r => r.UserId).ThenBy(r => r.From)
            .Select(r => new CallQualityReportDto(r.UserId, db.Users.Where(u => u.Id == r.UserId).Select(u => u.DisplayName).FirstOrDefault()
                ?? db.CallParticipants.Where(p => p.CallId == r.CallId && p.UserId == r.UserId).Select(p => p.GuestName).FirstOrDefault() ?? "", r.From, r.To,
                r.Quality, r.AudioPackets, r.RttMsAvg, r.RttMsMax, r.LossUpAvg, r.LossDownAvg, r.JitterMsAvg, r.Connection,
                r.VideoQuality, r.VideoPackets, r.VideoFrameLossAvg, r.VideoLossAvg, r.Network, r.Building, r.VideoFreezes, r.VideoFreezeMs,
                r.NodeLossUpAvg, r.NodeJitterUpMsAvg))
            .ToListAsync(ct);
}
