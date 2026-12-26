using System.Security.Cryptography;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using BlueChat.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Infrastructure.Files;

/// <summary>Resumable uploads (tus 1.0 core + creation, spec §8.7) into the S3 store. Bytes become 8 MiB multipart parts
/// as they arrive; what is left over is kept as a "tail" object, so an upload continues on any API node after a dropped
/// connection. A PATCH locks the file row, so two requests for one upload cannot interleave.</summary>
public sealed class FileUploads(
    BlueChatDbContext db,
    ICurrentUser currentUser,
    IObjectStore store,
    IPolicyResolver policies,
    BcSettings settings,
    TimeProvider clock)
{
    public const int PartSize = 8 * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private string Bucket => settings.FilesBucket;

    /// <summary>Starts an upload for a channel post (T-083): the caller must be able to post in the channel (a member of the
    /// team, of a private channel too, and the team not archived).</summary>
    public async Task<FileItem> CreateForChannelAsync(Guid teamId, Guid channelId, string name, long length, CancellationToken ct)
    {
        var channel = await ChannelReaders.Readable(db, currentUser.UserId).AsNoTracking().FirstOrDefaultAsync(item => item.Id == channelId && item.TeamId == teamId, ct);
        var team = await db.Teams.AsNoTracking().FirstOrDefaultAsync(item => item.Id == teamId, ct);
        if (channel is null || team is null)
        {
            throw AppException.NotFound("channel_not_found");
        }

        if (team.ArchivedAt is not null)
        {
            throw AppException.BadRequest("team_archived");
        }

        return await StartAsync(channelId, channelId, name, length, ct);
    }

    public async Task<FileItem> CreateAsync(Guid conversationId, string name, long length, CancellationToken ct)
    {
        var isMember = await db.ConversationMembers.AnyAsync(member => member.ConversationId == conversationId
            && member.UserId == currentUser.UserId && member.LeftAt == null, ct);
        if (!isMember)
        {
            throw AppException.NotFound("conversation_not_found");
        }

        return await StartAsync(conversationId, null, name, length, ct);
    }

    /// <summary>
    /// A copy of a file the caller may read, ready to send in this chat (T-335, "Attach files" from the cloud): a new file of theirs here,
    /// so the chat's own readers read it and deleting it here leaves the original. Copied part by part, never whole in memory.
    /// </summary>
    public async Task<FileItem> CopyIntoAsync(FileItem source, Guid conversationId, CancellationToken ct)
    {
        var isMember = await db.ConversationMembers.AnyAsync(member => member.ConversationId == conversationId
            && member.UserId == currentUser.UserId && member.LeftAt == null, ct);
        if (!isMember)
        {
            throw AppException.NotFound("conversation_not_found");
        }

        return await CopyAsync(source, conversationId, null, ct);
    }

    /// <summary>A copy of a file the caller may read, ready to attach to a channel post (T-338): the same checks as an upload there.</summary>
    public async Task<FileItem> CopyIntoChannelAsync(FileItem source, Guid teamId, Guid channelId, CancellationToken ct)
    {
        var channel = await ChannelReaders.Readable(db, currentUser.UserId).AsNoTracking().FirstOrDefaultAsync(item => item.Id == channelId && item.TeamId == teamId, ct);
        var team = await db.Teams.AsNoTracking().FirstOrDefaultAsync(item => item.Id == teamId, ct);
        if (channel is null || team is null)
        {
            throw AppException.NotFound("channel_not_found");
        }

        if (team.ArchivedAt is not null)
        {
            throw AppException.BadRequest("team_archived");
        }

        return await CopyAsync(source, channelId, channelId, ct);
    }

    /// <summary>Refuses a file type the organisation blocks (T-493), and notes it on the detections report.</summary>
    public async Task RequireAllowedTypeAsync(string name, Guid conversationId, CancellationToken ct)
    {
        if ((await policies.MessagingAsync(currentUser.UserId, ct)).Blocks(name))
        {
            await BlockedAsync(name, conversationId, ct);
            throw AppException.BadRequest("file_type_blocked");
        }
    }

    /// <summary>Takes back a copy that found no place: its bytes and its row go at once instead of waiting for the cleanup.</summary>
    public async Task DiscardAsync(FileItem copy, CancellationToken ct)
    {
        await store.DeleteAsync(Bucket, copy.ObjectKey, ct);
        if (copy.HasPreview)
        {
            await store.DeleteAsync(Bucket, copy.PreviewKey, ct);
        }

        await db.Files.Where(file => file.Id == copy.Id).ExecuteUpdateAsync(set => set.SetProperty(file => file.DeletedAt, clock.GetUtcNow()), ct);
    }

    /// <summary>A refused file goes on the detections report (T-525), saved on its own since the request then fails.</summary>
    private async Task BlockedAsync(string name, Guid conversationId, CancellationToken ct)
    {
        db.SecurityDetections.Add(new SecurityDetection
        {
            Kind = SecurityDetectionKind.BlockedFileType, UserId = currentUser.UserId, ConversationId = conversationId,
            Subject = SecurityDetection.Cut(name, SecurityDetectionRules.MaxSubject),
        });
        await db.SaveChangesAsync(ct);
    }

    private async Task<FileItem> CopyAsync(FileItem source, Guid conversationId, Guid? channelId, CancellationToken ct)
    {
        var messaging = await policies.MessagingAsync(currentUser.UserId, ct);
        var limit = (long)messaging.MaxChatFileMegabytes * 1024 * 1024;
        if (source.Size > limit)
        {
            throw new AppException(413, "file_too_large");
        }

        if (messaging.Blocks(source.Name))
        {
            await BlockedAsync(source.Name, conversationId, ct);
            throw AppException.BadRequest("file_type_blocked");
        }

        var copy = new FileItem
        {
            ConversationId = conversationId,
            ChannelId = channelId,
            UploadedBy = currentUser.UserId,
            Name = source.Name,
            Size = source.Size,
            ContentType = source.ContentType,
            Inline = source.Inline,
            Sha256 = source.Sha256,
            ObjectKey = $"{currentUser.TenantId:N}/{conversationId:N}/{Guid.CreateVersion7():N}",
        };
        await using (var stored = await store.GetAsync(Bucket, source.ObjectKey, ct) ?? throw AppException.NotFound("file_not_found"))
        {
            if (source.Size == 0)
            {
                await store.PutAsync(Bucket, copy.ObjectKey, ReadOnlyMemory<byte>.Empty, copy.ContentType, ct);
            }
            else
            {
                var uploadId = await store.StartMultipartAsync(Bucket, copy.ObjectKey, copy.ContentType, ct);
                try
                {
                    var parts = new List<UploadedPart>();
                    var buffer = new byte[PartSize];
                    int read;
                    while ((read = await ReadFullAsync(stored.Content, buffer, ct)) > 0)
                    {
                        parts.Add(await store.UploadPartAsync(Bucket, copy.ObjectKey, uploadId, parts.Count + 1, buffer.AsMemory(0, read), ct));
                    }

                    await store.CompleteMultipartAsync(Bucket, copy.ObjectKey, uploadId, parts, ct);
                }
                catch
                {
                    await store.AbortMultipartAsync(Bucket, copy.ObjectKey, uploadId, CancellationToken.None);
                    throw;
                }
            }
        }

        if (source.HasPreview && await store.GetAsync(Bucket, source.PreviewKey, ct) is { } small)
        {
            await using (small)
            {
                using var bytes = new MemoryStream();
                await small.Content.CopyToAsync(bytes, ct);
                await store.PutAsync(Bucket, copy.PreviewKey, bytes.ToArray(), small.ContentType, ct);
                copy.HasPreview = true;
            }
        }

        copy.ReceivedBytes = source.Size;
        copy.Status = FileStatus.Ready;
        db.Files.Add(copy);
        await db.SaveChangesAsync(ct);
        return copy;
    }

    private async Task<FileItem> StartAsync(Guid conversationId, Guid? channelId, string name, long length, CancellationToken ct)
    {

        var messaging = await policies.MessagingAsync(currentUser.UserId, ct);
        var limit = (long)messaging.MaxChatFileMegabytes * 1024 * 1024;
        if (length < 0 || length > limit)
        {
            throw new AppException(413, "file_too_large");
        }

        // A type the organisation blocks (T-493) is refused before any byte is sent.
        if (messaging.Blocks(name))
        {
            await BlockedAsync(name, conversationId, ct);
            throw AppException.BadRequest("file_type_blocked");
        }

        var cleanName = CleanName(name);
        var file = new FileItem
        {
            ConversationId = conversationId,
            ChannelId = channelId,
            UploadedBy = currentUser.UserId,
            Name = cleanName,
            Size = length,
            ObjectKey = $"{currentUser.TenantId:N}/{conversationId:N}/{Guid.CreateVersion7():N}",
        };
        file.UploadId = await store.StartMultipartAsync(Bucket, file.ObjectKey, "application/octet-stream", ct);
        db.Files.Add(file);
        await db.SaveChangesAsync(ct);
        if (length == 0)
        {
            await FinishAsync(file, [], ct);
            await db.SaveChangesAsync(ct);
        }

        return file;
    }

    /// <summary>Offset and length of the caller's own upload (tus HEAD).</summary>
    public async Task<FileItem> GetOwnAsync(Guid fileId, CancellationToken ct) =>
        await db.Files.AsNoTracking().FirstOrDefaultAsync(file => file.Id == fileId && file.UploadedBy == currentUser.UserId, ct)
        ?? throw AppException.NotFound("file_not_found");

    /// <summary>Appends <paramref name="body"/> at <paramref name="offset"/> (tus PATCH). Whatever arrived before a broken
    /// connection is kept, so the client resumes from the offset HEAD reports.</summary>
    public async Task<FileItem> AppendAsync(Guid fileId, long offset, Stream body, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(CancellationToken.None);
        var rows = await db.Files.FromSql($"""
                SELECT * FROM files.files
                WHERE id = {fileId} AND tenant_id = {currentUser.TenantId} AND uploaded_by = {currentUser.UserId} AND deleted_at IS NULL
                FOR UPDATE
                """).IgnoreQueryFilters().ToListAsync(CancellationToken.None);
        var file = rows.SingleOrDefault() ?? throw AppException.NotFound("file_not_found");
        if (file.Status != FileStatus.Uploading)
        {
            throw AppException.Conflict("file_not_uploading");
        }

        if (offset != file.ReceivedBytes)
        {
            throw AppException.Conflict("upload_offset_mismatch");
        }

        var parts = JsonSerializer.Deserialize<List<UploadedPart>>(file.Parts, Json)!;
        var buffer = new byte[PartSize];
        var filled = 0;
        var oldTail = TailKey(file);
        if (file.TailLength > 0)
        {
            await using var tail = await store.GetAsync(Bucket, oldTail, CancellationToken.None)
                ?? throw new InvalidOperationException("The tail of an upload is missing.");
            filled = await ReadFullAsync(tail.Content, buffer.AsMemory(0, file.TailLength), CancellationToken.None);
        }

        try
        {
            while (true)
            {
                var remaining = file.Size - (file.ReceivedBytes - file.TailLength + filled);
                if (remaining <= 0)
                {
                    break;
                }

                var read = await body.ReadAsync(buffer.AsMemory(filled, (int)Math.Min(buffer.Length - filled, remaining)), ct);
                if (read == 0)
                {
                    break;
                }

                filled += read;
                if (filled == buffer.Length)
                {
                    parts.Add(await store.UploadPartAsync(Bucket, file.ObjectKey, file.UploadId!, parts.Count + 1, buffer, CancellationToken.None));
                    file.ReceivedBytes += filled - file.TailLength;
                    file.TailLength = 0;
                    filled = 0;
                }
            }
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or Microsoft.AspNetCore.Http.BadHttpRequestException)
        {
            // The client went away: keep what arrived.
        }

        // Bytes beyond the last full part become the new tail.
        file.ReceivedBytes += filled - file.TailLength;
        file.TailLength = filled;
        var complete = file.ReceivedBytes == file.Size;
        if (complete && filled > 0)
        {
            // The last part may be short. Once it is uploaded the tail is part of the multipart upload.
            parts.Add(await store.UploadPartAsync(Bucket, file.ObjectKey, file.UploadId!, parts.Count + 1, buffer.AsMemory(0, filled), CancellationToken.None));
            file.TailLength = 0;
        }
        else if (filled > 0)
        {
            // The tail object is named by where it starts. A tail that starts at a new part boundary goes to a new key, so
            // if this transaction does not commit, the row's old tail is still intact; a longer tail at the same start
            // keeps the old bytes as its prefix.
            await store.PutAsync(Bucket, TailKey(file), buffer.AsMemory(0, filled), "application/octet-stream", CancellationToken.None);
        }

        file.Parts = JsonSerializer.Serialize(parts, Json);
        await db.SaveChangesAsync(CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);
        if (oldTail != TailKey(file) || complete)
        {
            await store.DeleteAsync(Bucket, oldTail, CancellationToken.None);
        }

        if (complete)
        {
            // After the commit: if finishing fails, a retried PATCH at offset = size finishes again.
            await FinishAsync(file, parts, CancellationToken.None);
            await db.SaveChangesAsync(CancellationToken.None);
        }

        return file;
    }

    /// <summary>Joins the parts, then reads the object once to hash it and inspect its leading bytes. A program or
    /// script is deleted and the file marked blocked.</summary>
    private async Task FinishAsync(FileItem file, List<UploadedPart> parts, CancellationToken ct)
    {
        if (parts.Count == 0)
        {
            await store.AbortMultipartAsync(Bucket, file.ObjectKey, file.UploadId!, ct);
            await store.PutAsync(Bucket, file.ObjectKey, ReadOnlyMemory<byte>.Empty, "application/octet-stream", ct);
        }
        else
        {
            try
            {
                await store.CompleteMultipartAsync(Bucket, file.ObjectKey, file.UploadId!, parts, ct);
            }
            catch (HttpRequestException error) when (error.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                // Completed by an earlier attempt that failed before recording it: the object must exist.
                await using var existing = await store.GetAsync(Bucket, file.ObjectKey, ct);
                if (existing is null)
                {
                    throw;
                }
            }
        }

        byte[] head;
        string sha;
        await using (var stored = await store.GetAsync(Bucket, file.ObjectKey, ct) ?? throw new InvalidOperationException("Upload vanished."))
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var chunk = new byte[81920];
            var start = new byte[FileInspector.HeadLength];
            var headLength = 0;
            int read;
            while ((read = await stored.Content.ReadAsync(chunk, ct)) > 0)
            {
                hash.AppendData(chunk, 0, read);
                var copy = Math.Min(read, start.Length - headLength);
                chunk.AsSpan(0, copy).CopyTo(start.AsSpan(headLength));
                headLength += copy;
            }

            head = start[..headLength];
            sha = Convert.ToHexStringLower(hash.GetHashAndReset());
        }

        var inspection = FileInspector.Inspect(head, file.Name);
        file.Sha256 = sha;
        file.ContentType = inspection.ContentType;
        file.Inline = inspection.Inline;
        file.UploadId = null;
        file.TailLength = 0;
        file.Parts = "[]";
        file.UpdatedAt = clock.GetUtcNow();
        if (inspection.Blocked)
        {
            await store.DeleteAsync(Bucket, file.ObjectKey, ct);
            file.Status = FileStatus.Blocked;
        }
        else
        {
            file.Status = FileStatus.Ready;
        }
    }

    private static string TailKey(FileItem file) =>
        $"{file.ObjectKey}.tail.{(file.ReceivedBytes - file.TailLength).ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    private static async Task<int> ReadFullAsync(Stream stream, Memory<byte> target, CancellationToken ct)
    {
        var total = 0;
        int read;
        while (total < target.Length && (read = await stream.ReadAsync(target[total..], ct)) > 0)
        {
            total += read;
        }

        return total;
    }

    /// <summary>A plain file name: no folders, no control characters, at most 255 characters.</summary>
    public static string CleanName(string name)
    {
        var plain = Path.GetFileName(name.Replace('\\', '/'));
        // Windows drops trailing dots and spaces when saving, so "run.bat." must be judged (and stored) as "run.bat".
        plain = new string(plain.Where(c => !char.IsControl(c) && c is not ('<' or '>' or ':' or '"' or '|' or '?' or '*')).ToArray())
            .Trim().TrimEnd('.', ' ');
        if (plain.Length == 0)
        {
            plain = "file";
        }

        if (plain.Length <= 255)
        {
            return plain;
        }

        var extension = Path.GetExtension(plain);
        return extension.Length is > 0 and <= 20 ? plain[..(255 - extension.Length)] + extension : plain[..255];
    }
}
