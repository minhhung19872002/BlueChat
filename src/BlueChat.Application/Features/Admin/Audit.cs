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
public sealed record GetAuditLog(DateTimeOffset? From, DateTimeOffset? To, string? Action, Guid? UserId, long? Before, int Limit = 100, string? Keyword = null)
    : IRequest<IReadOnlyList<AuditRowDto>>;

/// <summary>The same rows as CSV (UTF-8 with BOM), oldest first, at most <see cref="AuditExport.MaxRows"/>.</summary>
public sealed record ExportAuditLog(DateTimeOffset? From, DateTimeOffset? To, string? Action, Guid? UserId, string? Keyword = null) : IRequest<string>;

public static class AuditExport
{
    public const int MaxRows = 50_000;

    internal static IQueryable<AuditLog> Query(BlueChatDbContext db, Guid tenantId, DateTimeOffset? from, DateTimeOffset? to, string? action, Guid? userId,
        string? keyword = null)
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

        // A keyword anywhere in the row (T-733; Microsoft Purview "Search the audit log", updated 2026-12-08, read 2026-12-16:
        // "Keyword Search"): who, address, what was changed and its old and new values, any case.
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var pattern = "%" + keyword.Trim()[..Math.Min(keyword.Trim().Length, 200)].Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            // The person's name too: rows keep who by id (BUG-244).
            var people = db.Users.IgnoreQueryFilters().Where(u => u.TenantId == tenantId && EF.Functions.ILike(u.DisplayName, pattern)).Select(u => (Guid?)u.Id);
            // The old and new values are jsonb: searched as their text.
            var matching = db.Database.SqlQuery<long>($"""
                SELECT id AS "Value" FROM audit.audit_logs WHERE tenant_id = {tenantId} AND (action ILIKE {pattern} OR actor ILIKE {pattern}
                OR ip ILIKE {pattern} OR entity ILIKE {pattern} OR entity_id ILIKE {pattern} OR old_value::text ILIKE {pattern} OR new_value::text ILIKE {pattern})
                """);
            rows = rows.Where(a => matching.Contains(a.Id) || people.Contains(a.UserId));
        }

        return rows;
    }

    /// <summary>The names of the people in these rows, also of those who have left since.</summary>
    internal static async Task<IReadOnlyDictionary<Guid, string>> NamesAsync(BlueChatDbContext db, Guid tenantId, IReadOnlyList<AuditLog> rows, CancellationToken ct)
    {
        var ids = rows.Where(a => a.Actor is null && a.UserId is not null).Select(a => a.UserId!.Value).Distinct().ToList();
        return await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.TenantId == tenantId && ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
    }

    internal static string? Who(AuditLog a, IReadOnlyDictionary<Guid, string> names) => a.Actor ?? (a.UserId is { } id ? names.GetValueOrDefault(id) : null);

    internal static AuditRowDto Dto(AuditLog a, IReadOnlyDictionary<Guid, string> names) => new(a.Id, a.OccurredAt, a.Action, a.Result, a.UserId, Who(a, names), a.Ip, a.Entity, a.EntityId, a.OldValue, a.NewValue);
}

public sealed class GetAuditLogHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetAuditLog, IReadOnlyList<AuditRowDto>>
{
    public async Task<IReadOnlyList<AuditRowDto>> Handle(GetAuditLog request, CancellationToken ct)
    {
        var rows = AuditExport.Query(db, currentUser.TenantId, request.From, request.To, request.Action, request.UserId, request.Keyword);
        if (request.Before is { } before)
        {
            rows = rows.Where(a => a.Id < before);
        }

        var page = await rows.OrderByDescending(a => a.Id).Take(Math.Clamp(request.Limit, 1, 500)).ToListAsync(ct);
        var names = await AuditExport.NamesAsync(db, currentUser.TenantId, page, ct);
        return page.Select(a => AuditExport.Dto(a, names)).ToList();
    }
}

public sealed class ExportAuditLogHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<ExportAuditLog, string>
{
    public async Task<string> Handle(ExportAuditLog request, CancellationToken ct)
    {
        var rows = await AuditExport.Query(db, currentUser.TenantId, request.From, request.To, request.Action, request.UserId, request.Keyword)
            .OrderBy(a => a.Id).Take(AuditExport.MaxRows).ToListAsync(ct);
        var names = await AuditExport.NamesAsync(db, currentUser.TenantId, rows, ct);
        var csv = new StringBuilder("﻿");
        csv.Append("Id,Time,Action,Result,User,Actor,IP,Entity,Entity id,Old value,New value\r\n");
        foreach (var a in rows)
        {
            csv.Append(a.Id.ToString(CultureInfo.InvariantCulture)).Append(',').Append(CsvCells.Time(a.OccurredAt)).Append(',')
                .Append(CsvCells.Text(a.Action)).Append(',').Append(a.Result).Append(',').Append(a.UserId?.ToString() ?? "").Append(',')
                .Append(CsvCells.Text(AuditExport.Who(a, names))).Append(',').Append(CsvCells.Text(a.Ip)).Append(',').Append(CsvCells.Text(a.Entity)).Append(',')
                .Append(CsvCells.Text(a.EntityId)).Append(',').Append(CsvCells.Text(a.OldValue)).Append(',').Append(CsvCells.Text(a.NewValue)).Append("\r\n");
        }

        return csv.ToString();
    }
}
