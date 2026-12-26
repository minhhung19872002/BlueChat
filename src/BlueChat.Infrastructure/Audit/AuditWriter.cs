using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Infrastructure.Audit;

public sealed record AuditEntry(
    string Action,
    AuditResult Result,
    Guid? TenantId = null,
    Guid? UserId = null,
    string? Actor = null,
    string? Ip = null,
    string? UserAgent = null,
    string? Entity = null,
    string? EntityId = null,
    string? OldValueJson = null,
    string? NewValueJson = null);

/// <summary>
/// Appends to audit.audit_logs keeping a single hash chain. Writers are serialised with a transaction
/// level advisory lock, so two concurrent writers can never link to the same previous row. When the
/// caller already has a transaction open on the context, the audit row commits (or rolls back) with it.
/// The address and the browser come from the request being answered (BUG-244); work done outside a request has neither.
/// </summary>
public sealed class AuditWriter(BlueChatDbContext db, IHttpContextAccessor? http = null)
{
    private const long ChainLockKey = 0x426C756543686174; // "BlueChat"

    /// <summary>What is left of a row whose organisation was deleted: its place in the chain, nothing it said (BUG-350).</summary>
    public const string PurgedRow = "purged";

    /// <summary>The row that says how many of a deleted organisation's rows were emptied.</summary>
    public const string PurgeRecord = "tenant.purged";

    /// <summary>
    /// Empties the rows of an organisation being deleted. Every organisation shares the one chain, so its rows keep their hashes, or no
    /// other organisation's log would verify again; the chain itself then records how many were emptied, so emptying one by hand shows.
    /// Belongs to the caller's transaction.
    /// </summary>
    public async Task PurgeTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0})", [ChainLockKey], ct);
        var rows = await db.Database.ExecuteSqlAsync($"""
            UPDATE audit.audit_logs SET tenant_id = NULL, user_id = NULL, actor = NULL, ip = NULL, user_agent = NULL, action = {PurgedRow}, entity = NULL,
                entity_id = NULL, old_value = NULL, new_value = NULL, occurred_at = now()
            WHERE tenant_id = {tenantId}
            """, ct);
        await WriteAsync(new AuditEntry(PurgeRecord, AuditResult.Success, Entity: "tenant", EntityId: tenantId.ToString("D"),
            NewValueJson: JsonSerializer.Serialize(new { rows })), ct);
    }

    public async Task WriteAsync(AuditEntry e, CancellationToken ct = default)
    {
        var own = db.Database.CurrentTransaction is null;
        var tx = own ? await db.Database.BeginTransactionAsync(ct) : null;
        try
        {
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0})", [ChainLockKey], ct);
            var prev = await db.AuditLogs.OrderByDescending(x => x.Id).Select(x => x.Hash).FirstOrDefaultAsync(ct) ?? [];
            var row = new AuditLog
            {
                TenantId = e.TenantId,
                UserId = e.UserId,
                Actor = e.Actor,
                Ip = e.Ip ?? Address(http?.HttpContext),
                UserAgent = e.UserAgent ?? Browser(http?.HttpContext),
                Action = e.Action,
                Entity = e.Entity,
                EntityId = e.EntityId,
                OldValue = e.OldValueJson,
                NewValue = e.NewValueJson,
                Result = e.Result,
                // PostgreSQL keeps microseconds; hash exactly what is stored.
                OccurredAt = TruncateToMicroseconds(DateTimeOffset.UtcNow),
                PrevHash = prev,
            };
            row.Hash = ComputeHash(row);
            db.AuditLogs.Add(row);
            await db.SaveChangesAsync(ct);
            if (tx is not null)
            {
                await tx.CommitAsync(ct);
            }
        }
        finally
        {
            if (tx is not null)
            {
                await tx.DisposeAsync();
            }
        }
    }

    private static string? Address(HttpContext? context) =>
        context?.Connection.RemoteIpAddress is { } ip ? (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString() : null;

    private static string? Browser(HttpContext? context)
    {
        var agent = context?.Request.Headers.UserAgent.ToString();
        return string.IsNullOrEmpty(agent) ? null : agent.Length <= 512 ? agent : agent[..512];
    }

    public static DateTimeOffset TruncateToMicroseconds(DateTimeOffset t) =>
        new(t.UtcTicks - (t.UtcTicks % 10), TimeSpan.Zero);

    /// <summary>SHA-256 over prev_hash and a canonical, unambiguous encoding of every column.</summary>
    public static byte[] ComputeHash(AuditLog r)
    {
        var sb = new StringBuilder();
        void Field(string? v) => sb.Append(v is null ? "␀" : v.Replace("\u001f", "\u001f\u001f", StringComparison.Ordinal)).Append('\u001f');
        Field(r.TenantId?.ToString("D"));
        Field(r.UserId?.ToString("D"));
        Field(r.Actor);
        Field(r.Ip);
        Field(r.UserAgent);
        Field(r.Action);
        Field(r.Entity);
        Field(r.EntityId);
        Field(CanonicalJson(r.OldValue));
        Field(CanonicalJson(r.NewValue));
        Field(r.Result.ToString());
        Field(r.OccurredAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ", CultureInfo.InvariantCulture));
        var body = Encoding.UTF8.GetBytes(sb.ToString());
        var input = new byte[r.PrevHash.Length + body.Length];
        r.PrevHash.CopyTo(input, 0);
        body.CopyTo(input, r.PrevHash.Length);
        return SHA256.HashData(input);
    }

    /// <summary>
    /// jsonb does not keep the original text (key order, whitespace), so the hash covers a canonical form:
    /// object keys sorted ordinally, no whitespace, strings re-escaped, numbers as written.
    /// </summary>
    public static string? CanonicalJson(string? json)
    {
        if (json is null)
        {
            return null;
        }

        using var doc = JsonDocument.Parse(json);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            Write(doc.RootElement, w);
        }

        return Encoding.UTF8.GetString(ms.ToArray());

        static void Write(JsonElement e, Utf8JsonWriter w)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    w.WriteStartObject();
                    foreach (var p in e.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                    {
                        w.WritePropertyName(p.Name);
                        Write(p.Value, w);
                    }

                    w.WriteEndObject();
                    break;
                case JsonValueKind.Array:
                    w.WriteStartArray();
                    foreach (var item in e.EnumerateArray())
                    {
                        Write(item, w);
                    }

                    w.WriteEndArray();
                    break;
                default:
                    e.WriteTo(w);
                    break;
            }
        }
    }
}

public sealed record AuditVerification(bool Valid, long Checked, long? FirstBrokenId);

public sealed class AuditChainVerifier(BlueChatDbContext db)
{
    /// <summary>
    /// Walks the whole chain in id order and reports the first row whose links or content do not match. Rows emptied with their
    /// organisation count as whole while the chain records at least as many (BUG-350); one more is reported at the last of them.
    /// </summary>
    public async Task<AuditVerification> VerifyAsync(CancellationToken ct = default)
    {
        // One view of the log for the whole walk: a purge in between would show its emptied rows without its record.
        await using var view = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct) : null;
        byte[] prev = [];
        long count = 0, lastId = 0, emptied = 0, recorded = 0, lastEmptied = 0;
        while (true)
        {
            var batch = await db.AuditLogs.AsNoTracking().Where(x => x.Id > lastId).OrderBy(x => x.Id).Take(1000).ToListAsync(ct);
            if (batch.Count == 0)
            {
                return emptied > recorded ? new AuditVerification(false, count, lastEmptied) : new AuditVerification(true, count, null);
            }

            foreach (var row in batch)
            {
                var whole = CryptographicOperations.FixedTimeEquals(AuditWriter.ComputeHash(row), row.Hash);
                if (!CryptographicOperations.FixedTimeEquals(row.PrevHash, prev) || (!whole && !IsEmptied(row)))
                {
                    return new AuditVerification(false, count, row.Id);
                }

                if (!whole)
                {
                    emptied++;
                    lastEmptied = row.Id;
                }
                else if (row is { Action: AuditWriter.PurgeRecord, NewValue: { } value })
                {
                    using var record = JsonDocument.Parse(value);
                    recorded += record.RootElement.GetProperty("rows").GetInt64();
                }

                prev = row.Hash;
                lastId = row.Id;
                count++;
            }
        }
    }

    private static bool IsEmptied(AuditLog row) => row is
    {
        Action: AuditWriter.PurgedRow, TenantId: null, UserId: null, Actor: null, Ip: null, UserAgent: null, Entity: null, EntityId: null, OldValue: null, NewValue: null,
    };
}
