using System.Globalization;
using System.Text;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Admin;

/// <summary>Walks the whole audit hash chain (spec §10.2 "append-only, chuỗi băm").</summary>
public sealed record VerifyAuditChain : IRequest<AuditVerification>;

public sealed class VerifyAuditChainHandler(AuditChainVerifier verifier) : IRequestHandler<VerifyAuditChain, AuditVerification>
{
    public Task<AuditVerification> Handle(VerifyAuditChain request, CancellationToken ct) => verifier.VerifyAsync(ct);
}

/// <summary>One audit row as admins read it.</summary>
public sealed record AuditRowDto(long Id, DateTimeOffset OccurredAt, string Action, AuditResult Result, Guid? UserId, string? Actor, string? Ip,
    string? Entity, string? EntityId, string? OldValue, string? NewValue);

/// <summary>
/// The organisation's audit log, newest first (T-243, docs/00 D52): optionally from/to a time, actions starting with a
/// prefix, one person; paged with <c>Before</c> (the last row's id). Only the caller's own organisation's rows.
/// </summary>
public sealed record GetAuditLog(DateTimeOffset? From, DateTimeOffset? To, string? Action, Guid? UserId, long? Before, int Limit = 100)
    : IRequest<IReadOnlyList<AuditRowDto>>;

/// <summary>The same rows as CSV (UTF-8 with BOM), oldest first, at most <see cref="AuditExport.MaxRows"/>.</summary>
public sealed record ExportAuditLog(DateTimeOffset? From, DateTimeOffset? To, string? Action, Guid? UserId) : IRequest<string>;

public static class AuditExport
{
    public const int MaxRows = 50_000;

    internal static IQueryable<AuditLog> Query(BlueChatDbContext db, Guid tenantId, DateTimeOffset? from, DateTimeOffset? to, string? action, Guid? userId)
    {
        // The table has no tenant filter of its own (append-only, chained across tenants): always narrow to the caller's.
        var rows = db.AuditLogs.AsNoTracking().Where(a => a.TenantId == tenantId);
        if (from is { } f)
        {
            rows = rows.Where(a => a.OccurredAt >= f);
        }

        if (to is { } t)
        {
            rows = rows.Where(a => a.OccurredAt < t);
        }

        if (!string.IsNullOrWhiteSpace(action))
        {
            var prefix = action.Trim();
            rows = rows.Where(a => a.Action.StartsWith(prefix));
        }

        if (userId is { } u)
        {
            rows = rows.Where(a => a.UserId == u);
        }

        return rows;
    }

    internal static AuditRowDto Dto(AuditLog a) => new(a.Id, a.OccurredAt, a.Action, a.Result, a.UserId, a.Actor, a.Ip, a.Entity, a.EntityId, a.OldValue, a.NewValue);
}

public sealed class GetAuditLogHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetAuditLog, IReadOnlyList<AuditRowDto>>
{
    public async Task<IReadOnlyList<AuditRowDto>> Handle(GetAuditLog request, CancellationToken ct)
    {
        var rows = AuditExport.Query(db, currentUser.TenantId, request.From, request.To, request.Action, request.UserId);
        if (request.Before is { } before)
        {
            rows = rows.Where(a => a.Id < before);
        }

        var page = await rows.OrderByDescending(a => a.Id).Take(Math.Clamp(request.Limit, 1, 500)).ToListAsync(ct);
        return page.Select(AuditExport.Dto).ToList();
    }
}

public sealed class ExportAuditLogHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<ExportAuditLog, string>
{
    public async Task<string> Handle(ExportAuditLog request, CancellationToken ct)
    {
        var rows = await AuditExport.Query(db, currentUser.TenantId, request.From, request.To, request.Action, request.UserId)
            .OrderBy(a => a.Id).Take(AuditExport.MaxRows).ToListAsync(ct);
        var csv = new StringBuilder("﻿");
        csv.Append("Id,Time,Action,Result,User,Actor,IP,Entity,Entity id,Old value,New value\r\n");
        foreach (var a in rows)
        {
            csv.Append(a.Id.ToString(CultureInfo.InvariantCulture)).Append(',').Append(CsvCells.Time(a.OccurredAt)).Append(',')
                .Append(CsvCells.Text(a.Action)).Append(',').Append(a.Result).Append(',').Append(a.UserId?.ToString() ?? "").Append(',')
                .Append(CsvCells.Text(a.Actor)).Append(',').Append(CsvCells.Text(a.Ip)).Append(',').Append(CsvCells.Text(a.Entity)).Append(',')
                .Append(CsvCells.Text(a.EntityId)).Append(',').Append(CsvCells.Text(a.OldValue)).Append(',').Append(CsvCells.Text(a.NewValue)).Append("\r\n");
        }

        return csv.ToString();
    }
}
