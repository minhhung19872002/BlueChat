using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BlueChat.Application.Features.Calls;
using BlueChat.Application.Features.Search;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Admin;

/// <summary>What to look for (T-252, docs/00 D58): words in the text, senders, a period, chats and/or channel messages.</summary>
public sealed record EDiscoveryQuery(string? Text, IReadOnlyList<Guid>? SenderIds, DateTimeOffset? From, DateTimeOffset? To, RetentionLocations Locations);

/// <summary>What a hit carries beside its own text (BUG-301): <c>Kind</c> is subject (of a channel post), forwarded, poll, card or file.</summary>
public sealed record EDiscoveryPartDto(string Kind, string Text, string? Subject = null, string? WriterName = null, DateTimeOffset? SentAt = null);

public sealed record EDiscoveryHitDto(Guid MessageId, Guid ConversationId, string Where, Guid SenderId, string SenderName, DateTimeOffset SentAt, string Text,
    bool Deleted, int Versions, IReadOnlyList<EDiscoveryPartDto> Parts);

/// <summary>A file put straight into a channel's Files tab, without a post (BUG-356).</summary>
public sealed record EDiscoveryFileDto(Guid FileId, Guid TeamId, string TeamName, Guid ChannelId, string ChannelName, Guid AuthorId, string AuthorName, DateTimeOffset SavedAt,
    string Name, long Size, bool Deleted, int Versions);

public sealed record EDiscoveryResultDto(int Total, IReadOnlyList<EDiscoveryHitDto> First, int FilesTotal, IReadOnlyList<EDiscoveryFileDto> Files);

public sealed record SearchEDiscovery(EDiscoveryQuery Query) : IRequest<EDiscoveryResultDto>;

/// <summary>A ZIP: messages.jsonl (every hit with its earlier versions and attachments), files.jsonl when files of channels' Files tabs were
/// found (BUG-356), the files of both under files/, and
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
            var words = q.Text.Trim();
            var pattern = LikePattern.Contains(words);
            // So does everything a message carries (BUG-301): forwarded copies, cards, polls, a post's subject, the names of its files.
            // A union of ids, not an OR: the message's own text is then found by its trigram index.
            var all = db.Messages.IgnoreQueryFilters().Where(m => m.TenantId == tenantId);
            var subjects = CarriedContent.Subjects(db.Conversations.IgnoreQueryFilters().Where(c => c.TenantId == tenantId), pattern).Select(c => c.Id);
            var found = all.Where(m => EF.Functions.Like(BlueChatDbContext.Fold(m.BodyText), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter)).Select(m => m.Id)
                .Union(db.MessageVersions.IgnoreQueryFilters().Where(v => v.TenantId == tenantId
                    && EF.Functions.Like(BlueChatDbContext.Fold(v.BodyText), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter)).Select(v => v.MessageId))
                .Union(CarriedContent.InCopiesAndCards(db, words).IgnoreQueryFilters().Where(m => m.TenantId == tenantId).Select(m => m.Id))
                .Union(CarriedContent.InCopiesByWriter(db, tenantId, words).IgnoreQueryFilters().Where(m => m.TenantId == tenantId).Select(m => m.Id))
                .Union(CarriedContent.Polls(db, words).IgnoreQueryFilters().Where(p => p.TenantId == tenantId).Select(p => p.MessageId))
                .Union(all.Where(m => m.Sequence == 1 && subjects.Contains(m.ConversationId)).Select(m => m.Id))
                .Union(from a in db.Attachments.IgnoreQueryFilters()
                       join f in db.Files.IgnoreQueryFilters() on a.FileId equals f.Id
                       where a.TenantId == tenantId && f.TenantId == tenantId
                           && EF.Functions.Like(BlueChatDbContext.Fold(f.Name), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter)
                       select a.MessageId);
            rows = rows.Where(m => found.Contains(m.Id));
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

    /// <summary>The files put straight into a channel's Files tab (BUG-356) of which some content, the present or an earlier one, has the words in its
    /// name, was put in by one of the people and in the period. A deleted one while a legal hold keeps it; what retention removed is gone.</summary>
    internal static IQueryable<FileItem> LibraryFiles(BlueChatDbContext db, Guid tenantId, EDiscoveryQuery q)
    {
        var channels = (q.Locations & (RetentionLocations.ChannelMessages | RetentionLocations.ChannelFiles)) != 0;
        var contents = db.Files.IgnoreQueryFilters().Where(f => f.TenantId == tenantId);
        if (!string.IsNullOrWhiteSpace(q.Text))
        {
            var pattern = LikePattern.Contains(q.Text.Trim());
            contents = contents.Where(f => EF.Functions.Like(BlueChatDbContext.Fold(f.Name), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter));
        }

        if (q.SenderIds is { Count: > 0 } senders)
        {
            contents = contents.Where(f => senders.Contains(f.VersionBy ?? f.UploadedBy));
        }

        if (q.From is { } from)
        {
            contents = contents.Where(f => (f.VersionAt ?? f.CreatedAt) >= from);
        }

        if (q.To is { } to)
        {
            contents = contents.Where(f => (f.VersionAt ?? f.CreatedAt) < to);
        }

        var found = contents.Select(f => f.VersionOf ?? f.Id);
        return db.Files.IgnoreQueryFilters().AsNoTracking().Where(f => channels && f.TenantId == tenantId && f.LibraryAt != null && f.ChannelId != null && f.VersionOf == null
            && (f.Status == FileStatus.Kept || (f.Status == FileStatus.Ready && f.DeletedAt == null)) && found.Contains(f.Id));
    }

    /// <summary>These files with where they are and who put their present content in.</summary>
    internal static IQueryable<EDiscoveryFileDto> Described(BlueChatDbContext db, IQueryable<FileItem> files) =>
        from f in files
        join ch in db.Channels.IgnoreQueryFilters() on f.ChannelId equals ch.Id
        join t in db.Teams.IgnoreQueryFilters() on ch.TeamId equals t.Id
        select new EDiscoveryFileDto(f.Id, t.Id, t.Name, ch.Id, ch.Name, f.VersionBy ?? f.UploadedBy,
            db.Users.IgnoreQueryFilters().Where(u => u.Id == (f.VersionBy ?? f.UploadedBy)).Select(u => u.DisplayName).FirstOrDefault() ?? "",
            f.VersionAt ?? f.CreatedAt, f.Name, f.Size, f.DeletedAt != null, db.Files.IgnoreQueryFilters().Count(v => v.VersionOf == f.Id));

    internal static async Task<Dictionary<Guid, Poll>> PollsAsync(BlueChatDbContext db, Guid tenantId, List<Guid> messageIds, CancellationToken ct) =>
        await db.Polls.IgnoreQueryFilters().AsNoTracking().Where(p => p.TenantId == tenantId && messageIds.Contains(p.MessageId)).ToDictionaryAsync(p => p.MessageId, ct);

    /// <summary>Names of the writers of copies made before copies kept them.</summary>
    internal static async Task<Dictionary<Guid, string>> WritersAsync(BlueChatDbContext db, Guid tenantId, IEnumerable<string?> forwarded, CancellationToken ct)
    {
        var unnamed = forwarded.SelectMany(CarriedCopy.Read).Where(copy => copy.SenderName is null).Select(copy => copy.SenderId).Distinct().ToList();
        return unnamed.Count == 0 ? [] : await db.Users.IgnoreQueryFilters().Where(u => u.TenantId == tenantId && unnamed.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
    }

    internal static IReadOnlyList<PollOption> Options(Poll poll) => JsonSerializer.Deserialize<List<PollOption>>(poll.Options, JsonSerializerOptions.Web) ?? [];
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
        var newest = await (from m in rows.OrderByDescending(m => m.CreatedAt).Take(100)
                            join c in db.Conversations.IgnoreQueryFilters() on m.ConversationId equals c.Id
                            orderby m.CreatedAt descending
                            select new
                            {
                                m.Id, m.ConversationId, m.SenderId, m.CreatedAt, m.BodyText, Deleted = m.DeletedAt != null, m.ForwardedFrom, m.Card, m.Sequence,
                                Channel = c.Type == ConversationType.ChannelThread, c.Title,
                                Sender = db.Users.IgnoreQueryFilters().Where(u => u.Id == m.SenderId).Select(u => u.DisplayName).FirstOrDefault(), m.GuestName,
                                Versions = db.MessageVersions.IgnoreQueryFilters().Count(v => v.MessageId == m.Id),
                            }).ToListAsync(ct);
        var ids = newest.Select(m => m.Id).ToList();
        var polls = await EDiscoveryRules.PollsAsync(db, user.TenantId, ids, ct);
        var writers = await EDiscoveryRules.WritersAsync(db, user.TenantId, newest.Select(m => m.ForwardedFrom), ct);
        var files = (await (from a in db.Attachments.IgnoreQueryFilters()
                            join f in db.Files.IgnoreQueryFilters() on a.FileId equals f.Id
                            where ids.Contains(a.MessageId) && f.TenantId == user.TenantId
                            orderby a.SortOrder
                            select new { a.MessageId, f.Name }).ToListAsync(ct)).ToLookup(f => f.MessageId, f => f.Name);
        IEnumerable<EDiscoveryPartDto> Parts(Guid id, string text, string? subject, string? forwarded, string? card)
        {
            if (subject is not null)
            {
                yield return new EDiscoveryPartDto("subject", subject);
            }

            foreach (var copy in CarriedCopy.Read(forwarded))
            {
                yield return new EDiscoveryPartDto("forwarded", copy.BodyText ?? "", copy.Subject, copy.SenderName ?? writers.GetValueOrDefault(copy.SenderId), copy.SentAt);
            }

            // The poll's question is the message's own text, and so are most cards' words: said once.
            if (polls.TryGetValue(id, out var poll))
            {
                yield return new EDiscoveryPartDto("poll", string.Join(" · ", EDiscoveryRules.Options(poll).Select(option => option.Text)));
            }

            var words = CarriedContent.CardWords(card);
            if (words.Any(word => !text.Contains(word, StringComparison.Ordinal)))
            {
                yield return new EDiscoveryPartDto("card", string.Join(" · ", words));
            }

            foreach (var name in files[id])
            {
                yield return new EDiscoveryPartDto("file", name);
            }
        }

        var first = newest.Select(m => new EDiscoveryHitDto(m.Id, m.ConversationId, m.Channel ? "channel" : "chat", m.SenderId, m.GuestName is { } guest ? GuestSender.Shown(guest) : m.Sender ?? "", m.CreatedAt, m.BodyText,
            m.Deleted, m.Versions, [.. Parts(m.Id, m.BodyText, m.Channel && m.Sequence == 1 ? m.Title : null, m.ForwardedFrom, m.Card)])).ToList();
        var library = EDiscoveryRules.LibraryFiles(db, user.TenantId, request.Query);
        var filesTotal = await library.CountAsync(ct);
        var firstFiles = filesTotal == 0 ? [] : await EDiscoveryRules.Described(db, library.OrderByDescending(f => f.VersionAt ?? f.CreatedAt).Take(100)).ToListAsync(ct);
        // Searching other people's messages is itself audited.
        await audit.WriteAsync(new AuditEntry("ediscovery.search", AuditResult.Success, user.TenantId, user.UserId, Entity: "ediscovery",
            NewValueJson: JsonSerializer.Serialize(new { request.Query, total, filesTotal })), ct);
        return new EDiscoveryResultDto(total, first, filesTotal, [.. firstFiles.OrderByDescending(f => f.SavedAt)]);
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
        // Files put straight into a channel's Files tab (BUG-356).
        var library = await EDiscoveryRules.LibraryFiles(db, user.TenantId, request.Query).OrderBy(f => f.CreatedAt).Take(EDiscoveryRules.MaxExport).ToListAsync(ct);
        var libraryIds = library.Select(f => f.Id).ToList();
        var described = libraryIds.Count == 0 ? []
            : await EDiscoveryRules.Described(db, db.Files.IgnoreQueryFilters().Where(f => libraryIds.Contains(f.Id))).ToDictionaryAsync(f => f.FileId, ct);
        // What each of them held before (T-122), also of a deleted file a hold keeps (BUG-341).
        var attachedIds = attached.SelectMany(group => group).Select(x => x.Id).Concat(libraryIds).Distinct().ToList();
        var earlier = (await db.Files.IgnoreQueryFilters().AsNoTracking()
            .Where(f => f.TenantId == user.TenantId && f.VersionOf != null && attachedIds.Contains(f.VersionOf.Value) && (f.Status == FileStatus.Ready || f.Status == FileStatus.Kept))
            .OrderBy(f => f.Version).Select(f => new { FileId = f.VersionOf!.Value, f.Id, f.Name, f.Size, f.ContentType, f.ObjectKey, f.Version, At = f.VersionAt ?? f.CreatedAt,
                By = f.VersionBy ?? f.UploadedBy })
            .ToListAsync(ct)).ToLookup(f => f.FileId);
        var included = new Dictionary<Guid, (string Path, byte[] Bytes)>();
        var budget = EDiscoveryRules.MaxAttachmentBytes;
        var contents = attached.SelectMany(group => group).DistinctBy(x => x.Id).Select(f => (f.Id, f.Name, f.Size, f.ObjectKey))
            .Concat(library.Select(f => (f.Id, f.Name, f.Size, f.ObjectKey)))
            .Concat(earlier.SelectMany(group => group).Select(f => (f.Id, f.Name, f.Size, f.ObjectKey))).DistinctBy(f => f.Id).ToList();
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

        var polls = await EDiscoveryRules.PollsAsync(db, user.TenantId, ids, ct);
        var writers = await EDiscoveryRules.WritersAsync(db, user.TenantId, rows.Select(r => r.m.ForwardedFrom), ct);
        // The copies as stored, each with its writer's name.
        JsonNode? Forwarded(string? stored)
        {
            var copies = stored is null ? null : JsonNode.Parse(stored);
            foreach (var copy in copies?.AsArray().OfType<JsonObject>() ?? [])
            {
                if (copy["senderName"] is null && copy["senderId"]?.GetValue<Guid>() is { } writer)
                {
                    copy["senderName"] = writers.GetValueOrDefault(writer);
                }
            }

            return copies;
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
                sender = new { id = r.m.SenderId, name = r.m.GuestName ?? sender?.DisplayName, email = sender?.Email, withoutAccount = r.m.GuestName is not null }, sentAt = r.m.CreatedAt, editedAt = r.m.EditedAt,
                deletedAt = r.m.DeletedAt, text = r.m.BodyText, html = r.m.BodyHtml, card = r.m.Card, via = r.m.Via, byApp = r.m.ByApp,
                forwarded = Forwarded(r.m.ForwardedFrom),
                poll = polls.TryGetValue(r.m.Id, out var poll) ? new { question = poll.Question, options = EDiscoveryRules.Options(poll) } : null,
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
        var listed = new List<(string Name, byte[] Bytes)> { ("messages.jsonl", messages) };
        if (library.Count > 0)
        {
            var fileLines = new StringBuilder();
            foreach (var f in library)
            {
                var at = described.GetValueOrDefault(f.Id);
                fileLines.Append(JsonSerializer.Serialize(new
                {
                    fileId = f.Id, name = f.Name, size = f.Size, contentType = f.ContentType, teamId = at?.TeamId, teamName = at?.TeamName, channelId = f.ChannelId,
                    channelName = at?.ChannelName, folderId = f.FolderId, version = f.Version, savedBy = new { id = f.VersionBy ?? f.UploadedBy, name = at?.AuthorName },
                    savedAt = f.VersionAt ?? f.CreatedAt, deletedAt = f.DeletedAt, path = PathOf(f.Id),
                    versions = earlier[f.Id].Select(v => new
                    {
                        v.Version, fileId = v.Id, name = v.Name, size = v.Size, contentType = v.ContentType, savedBy = new { id = v.By }, savedAt = v.At, path = PathOf(v.Id),
                    }),
                }, Json)).Append('\n');
            }

            listed.Add(("files.jsonl", Encoding.UTF8.GetBytes(fileLines.ToString())));
        }

        var manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            createdAt = clock.GetUtcNow(), createdBy = user.UserId, tenantId = user.TenantId, query = request.Query, messages = rows.Count,
            libraryFiles = library.Count, truncated = rows.Count == EDiscoveryRules.MaxExport || library.Count == EDiscoveryRules.MaxExport,
            files = listed.Select(f => new { name = f.Name, bytes = (long)f.Bytes.Length, sha256 = Convert.ToHexStringLower(SHA256.HashData(f.Bytes)) })
                .Concat(included.Values.Select(f => new { name = f.Path, bytes = (long)f.Bytes.Length, sha256 = Convert.ToHexStringLower(SHA256.HashData(f.Bytes)) })),
            attachmentsLeftOut = contents.Count(f => !included.ContainsKey(f.Id)),
        }, Indented);

        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in listed.Concat(included.Values.Select(f => (f.Path, f.Bytes))).Append(("manifest.json", manifest)))
            {
                var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                await using var stream = entry.Open();
                await stream.WriteAsync(bytes, ct);
            }
        }

        await audit.WriteAsync(new AuditEntry("ediscovery.export", AuditResult.Success, user.TenantId, user.UserId, Entity: "ediscovery",
            NewValueJson: JsonSerializer.Serialize(new { request.Query, messages = rows.Count, libraryFiles = library.Count, sha256 = Convert.ToHexStringLower(SHA256.HashData(messages)) })), ct);
        return zip.ToArray();
    }

    /// <summary>A file name safe as a ZIP entry: no folders, no characters archive tools refuse.</summary>
    private static string SafeName(string name)
    {
        var clean = new string(name.Select(c => char.IsControl(c) || "/\\:*?\"<>|".Contains(c, StringComparison.Ordinal) ? '_' : c).ToArray()).Trim().TrimStart('.');
        return clean.Length == 0 ? "file" : clean.Length > 120 ? clean[..120] : clean;
    }
}
