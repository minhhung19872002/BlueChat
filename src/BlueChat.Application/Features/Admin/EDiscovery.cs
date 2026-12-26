using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Admin;

/// <summary>What to look for (T-252, docs/00 D58): words in the text, senders, a period, chats and/or channel messages.</summary>
public sealed record EDiscoveryQuery(string? Text, IReadOnlyList<Guid>? SenderIds, DateTimeOffset? From, DateTimeOffset? To, RetentionLocations Locations);

public sealed record EDiscoveryHitDto(Guid MessageId, Guid ConversationId, string Where, Guid SenderId, string SenderName, DateTimeOffset SentAt, string Text,
    bool Deleted, int Versions);

public sealed record EDiscoveryResultDto(int Total, IReadOnlyList<EDiscoveryHitDto> First);

public sealed record SearchEDiscovery(EDiscoveryQuery Query) : IRequest<EDiscoveryResultDto>;

/// <summary>A ZIP: messages.jsonl (every hit with its earlier versions and attachments), the attached files under files/, and
/// manifest.json (the query, counts, SHA-256 of each file). Attachments beyond <see cref="EDiscoveryRules.MaxAttachmentBytes"/>
/// in all are listed but left out (T-252).</summary>
public sealed record ExportEDiscovery(EDiscoveryQuery Query) : IRequest<byte[]>;

public static class EDiscoveryRules
{
    public const int MaxExport = 50_000;

    /// <summary>The attached files' bytes one export carries at most (the export is built in memory).</summary>
    public const long MaxAttachmentBytes = 200L * 1024 * 1024;

    internal static IQueryable<ChatMessage> Messages(BlueChatDbContext db, Guid tenantId, EDiscoveryQuery q)
    {
        // Deleted messages are discoverable (people deleted them, nothing removed them); removed-by-retention ones are gone.
        var rows = from m in db.Messages.IgnoreQueryFilters()
                   join c in db.Conversations.IgnoreQueryFilters() on m.ConversationId equals c.Id
                   where m.TenantId == tenantId && m.PurgedAt == null && m.Kind == MessageKind.Text
                         && (((q.Locations & RetentionLocations.Chats) != 0 && c.Type != ConversationType.ChannelThread)
                             || ((q.Locations & RetentionLocations.ChannelMessages) != 0 && c.Type == ConversationType.ChannelThread))
                   select m;
        if (!string.IsNullOrWhiteSpace(q.Text))
        {
            // Words as written (LIKE's own characters escaped), folded like every BlueChat search (accents and case aside).
            // Earlier versions count too: an edit cannot hide words.
            var pattern = LikePattern.Contains(q.Text.Trim());
            rows = rows.Where(m => EF.Functions.Like(BlueChatDbContext.Fold(m.BodyText), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter)
                || db.MessageVersions.IgnoreQueryFilters().Any(v => v.MessageId == m.Id
                    && EF.Functions.Like(BlueChatDbContext.Fold(v.BodyText), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter)));
        }

        if (q.SenderIds is { Count: > 0 } senders)
        {
            rows = rows.Where(m => senders.Contains(m.SenderId));
        }

        if (q.From is { } from)
        {
            rows = rows.Where(m => m.CreatedAt >= from);
        }

        if (q.To is { } to)
        {
            rows = rows.Where(m => m.CreatedAt < to);
        }

        return rows;
    }
}

public sealed class SearchEDiscoveryValidator : AbstractValidator<SearchEDiscovery>
{
    public SearchEDiscoveryValidator() => RuleFor(r => r.Query).Must(q => q is not null && q.Locations != RetentionLocations.None
        && (!string.IsNullOrWhiteSpace(q.Text) || q.SenderIds is { Count: > 0 }) && (q.Text ?? "").Length <= 200).WithErrorCode("ediscovery_query_invalid");
}

public sealed class ExportEDiscoveryValidator : AbstractValidator<ExportEDiscovery>
{
    public ExportEDiscoveryValidator() => RuleFor(r => r.Query).Must(q => q is not null && q.Locations != RetentionLocations.None
        && (!string.IsNullOrWhiteSpace(q.Text) || q.SenderIds is { Count: > 0 }) && (q.Text ?? "").Length <= 200).WithErrorCode("ediscovery_query_invalid");
}

public sealed class SearchEDiscoveryHandler(BlueChatDbContext db, ICurrentUser user, AuditWriter audit) : IRequestHandler<SearchEDiscovery, EDiscoveryResultDto>
{
    public async Task<EDiscoveryResultDto> Handle(SearchEDiscovery request, CancellationToken ct)
    {
        var rows = EDiscoveryRules.Messages(db, user.TenantId, request.Query);
        var total = await rows.CountAsync(ct);
        var first = await (from m in rows.OrderByDescending(m => m.CreatedAt).Take(100)
                           join c in db.Conversations.IgnoreQueryFilters() on m.ConversationId equals c.Id
                           select new EDiscoveryHitDto(m.Id, m.ConversationId, c.Type == ConversationType.ChannelThread ? "channel" : "chat", m.SenderId,
                               db.Users.IgnoreQueryFilters().Where(u => u.Id == m.SenderId).Select(u => u.DisplayName).FirstOrDefault() ?? "",
                               m.CreatedAt, m.BodyText, m.DeletedAt != null, db.MessageVersions.IgnoreQueryFilters().Count(v => v.MessageId == m.Id)))
            .ToListAsync(ct);
        // Searching other people's messages is itself audited.
        await audit.WriteAsync(new AuditEntry("ediscovery.search", AuditResult.Success, user.TenantId, user.UserId, Entity: "ediscovery",
            NewValueJson: JsonSerializer.Serialize(new { request.Query, total })), ct);
        return new EDiscoveryResultDto(total, first);
    }
}

public sealed class ExportEDiscoveryHandler(BlueChatDbContext db, ICurrentUser user, AuditWriter audit, TimeProvider clock,
    BlueChat.Infrastructure.Storage.IObjectStore store, BlueChat.Infrastructure.Configuration.BcSettings settings) : IRequestHandler<ExportEDiscovery, byte[]>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly JsonSerializerOptions Indented = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public async Task<byte[]> Handle(ExportEDiscovery request, CancellationToken ct)
    {
        var rows = await (from m in EDiscoveryRules.Messages(db, user.TenantId, request.Query).OrderBy(m => m.CreatedAt).Take(EDiscoveryRules.MaxExport)
                          join c in db.Conversations.IgnoreQueryFilters() on m.ConversationId equals c.Id
                          select new { m, c.Type, c.Title, c.TeamId, c.ChannelId }).ToListAsync(ct);
        var ids = rows.Select(r => r.m.Id).ToList();
        var versions = (await db.MessageVersions.IgnoreQueryFilters().Where(v => ids.Contains(v.MessageId)).OrderBy(v => v.Version).ToListAsync(ct))
            .ToLookup(v => v.MessageId);
        var senders = rows.Select(r => r.m.SenderId).Distinct().ToList();
        var names = await db.Users.IgnoreQueryFilters().Where(u => senders.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => new { u.DisplayName, u.Email }, ct);
        // Attached files of these messages, this organisation's only (T-252); deleted messages keep theirs while held.
        var attached = (await (from a in db.Attachments.IgnoreQueryFilters()
                               join f in db.Files.IgnoreQueryFilters() on a.FileId equals f.Id
                               where ids.Contains(a.MessageId) && f.TenantId == user.TenantId
                                   && (f.Status == FileStatus.Ready || f.Status == FileStatus.Kept)
                               orderby a.MessageId, f.Name
                               select new { a.MessageId, f.Id, f.Name, f.Size, f.ContentType, f.ObjectKey, f.DeletedAt }).ToListAsync(ct)).ToLookup(x => x.MessageId);
        // What each of them held before (T-122), also of a deleted file a hold keeps (BUG-341).
        var attachedIds = attached.SelectMany(group => group).Select(x => x.Id).Distinct().ToList();
        var earlier = (await db.Files.IgnoreQueryFilters().AsNoTracking()
            .Where(f => f.TenantId == user.TenantId && f.VersionOf != null && attachedIds.Contains(f.VersionOf.Value) && (f.Status == FileStatus.Ready || f.Status == FileStatus.Kept))
            .OrderBy(f => f.Version).Select(f => new { FileId = f.VersionOf!.Value, f.Id, f.Name, f.Size, f.ContentType, f.ObjectKey, f.Version, At = f.VersionAt ?? f.CreatedAt })
            .ToListAsync(ct)).ToLookup(f => f.FileId);
        var included = new Dictionary<Guid, (string Path, byte[] Bytes)>();
        var budget = EDiscoveryRules.MaxAttachmentBytes;
        var contents = attached.SelectMany(group => group).DistinctBy(x => x.Id).Select(f => (f.Id, f.Name, f.Size, f.ObjectKey))
            .Concat(earlier.SelectMany(group => group).Select(f => (f.Id, f.Name, f.Size, f.ObjectKey))).ToList();
        foreach (var file in contents)
        {
            if (file.Size > budget)
            {
                continue;
            }

            await using var body = await store.GetAsync(settings.FilesBucket, file.ObjectKey, ct);
            if (body is null)
            {
                continue;
            }

            using var copy = new MemoryStream();
            await body.Content.CopyToAsync(copy, ct);
            budget -= copy.Length;
            included[file.Id] = ($"files/{file.Id:N}/{SafeName(file.Name)}", copy.ToArray());
        }

        string? PathOf(Guid id) => included.TryGetValue(id, out var file) ? file.Path : null;
        var lines = new StringBuilder();
        foreach (var r in rows)
        {
            var sender = names.GetValueOrDefault(r.m.SenderId);
            lines.Append(JsonSerializer.Serialize(new
            {
                id = r.m.Id, conversationId = r.m.ConversationId, location = r.Type == ConversationType.ChannelThread ? "channel" : "chat",
                conversationTitle = r.Title, teamId = r.TeamId, channelId = r.ChannelId, sequence = r.m.Sequence,
                sender = new { id = r.m.SenderId, name = sender?.DisplayName, email = sender?.Email }, sentAt = r.m.CreatedAt, editedAt = r.m.EditedAt,
                deletedAt = r.m.DeletedAt, text = r.m.BodyText, html = r.m.BodyHtml, card = r.m.Card, via = r.m.Via, byApp = r.m.ByApp,
                versions = versions[r.m.Id].Select(v => new { v.Version, text = v.BodyText, html = v.BodyHtml, savedAt = v.CreatedAt }),
                attachments = attached[r.m.Id].Select(f => new
                {
                    fileId = f.Id, name = f.Name, size = f.Size, contentType = f.ContentType,
                    deletedAt = f.DeletedAt, path = PathOf(f.Id),
                    versions = earlier[f.Id].Select(v => new { v.Version, fileId = v.Id, size = v.Size, contentType = v.ContentType, savedAt = v.At, path = PathOf(v.Id) }),
                }),
            }, Json)).Append('\n');
        }

        var messages = Encoding.UTF8.GetBytes(lines.ToString());
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            createdAt = clock.GetUtcNow(), createdBy = user.UserId, tenantId = user.TenantId, query = request.Query, messages = rows.Count,
            truncated = rows.Count == EDiscoveryRules.MaxExport,
            files = new[] { new { name = "messages.jsonl", bytes = (long)messages.Length, sha256 = Convert.ToHexStringLower(SHA256.HashData(messages)) } }
                .Concat(included.Values.Select(f => new { name = f.Path, bytes = (long)f.Bytes.Length, sha256 = Convert.ToHexStringLower(SHA256.HashData(f.Bytes)) })),
            attachmentsLeftOut = contents.Count(f => !included.ContainsKey(f.Id)),
        }, Indented);

        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in new[] { ("messages.jsonl", messages) }.Concat(included.Values.Select(f => (f.Path, f.Bytes))).Append(("manifest.json", manifest)))
            {
                var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                await using var stream = entry.Open();
                await stream.WriteAsync(bytes, ct);
            }
        }

        await audit.WriteAsync(new AuditEntry("ediscovery.export", AuditResult.Success, user.TenantId, user.UserId, Entity: "ediscovery",
            NewValueJson: JsonSerializer.Serialize(new { request.Query, messages = rows.Count, sha256 = Convert.ToHexStringLower(SHA256.HashData(messages)) })), ct);
        return zip.ToArray();
    }

    /// <summary>A file name safe as a ZIP entry: no folders, no characters archive tools refuse.</summary>
    private static string SafeName(string name)
    {
        var clean = new string(name.Select(c => char.IsControl(c) || "/\\:*?\"<>|".Contains(c, StringComparison.Ordinal) ? '_' : c).ToArray()).Trim().TrimStart('.');
        return clean.Length == 0 ? "file" : clean.Length > 120 ? clean[..120] : clean;
    }
}
