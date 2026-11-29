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

    public async Task<FileItem> CreateAsync(Guid conversationId, string name, long length, CancellationToken ct)
    {
        var isMember = await db.ConversationMembers.AnyAsync(member => member.ConversationId == conversationId
            && member.UserId == currentUser.UserId && member.LeftAt == null, ct);
        if (!isMember)
        {
            throw AppException.NotFound("conversation_not_found");
        }

        var limit = (long)(await policies.MessagingAsync(currentUser.UserId, ct)).MaxChatFileMegabytes * 1024 * 1024;
        if (length < 0 || length > limit)
        {
            throw new AppException(413, "file_too_large");
        }

        var cleanName = CleanName(name);
        var file = new FileItem
        {
            ConversationId = conversationId,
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
        if (file.TailLength > 0)
        {
            await using var tail = await store.GetAsync(Bucket, TailKey(file), CancellationToken.None)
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
        file.Parts = JsonSerializer.Serialize(parts, Json);
        if (file.ReceivedBytes == file.Size)
        {
            if (filled > 0)
            {
                parts.Add(await store.UploadPartAsync(Bucket, file.ObjectKey, file.UploadId!, parts.Count + 1, buffer.AsMemory(0, filled), CancellationToken.None));
            }

            await FinishAsync(file, parts, CancellationToken.None);
        }
        else if (filled > 0)
        {
            await store.PutAsync(Bucket, TailKey(file), buffer.AsMemory(0, filled), "application/octet-stream", CancellationToken.None);
        }

        await db.SaveChangesAsync(CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);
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
            await store.CompleteMultipartAsync(Bucket, file.ObjectKey, file.UploadId!, parts, ct);
        }

        await store.DeleteAsync(Bucket, TailKey(file), ct);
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

    private static string TailKey(FileItem file) => file.ObjectKey + ".tail";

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
        plain = new string(plain.Where(c => !char.IsControl(c) && c is not ('<' or '>' or ':' or '"' or '|' or '?' or '*')).ToArray()).Trim();
        if (plain.Length == 0 || plain is "." or "..")
        {
            plain = "file";
        }

        return plain.Length <= 255 ? plain : plain[..(255 - Path.GetExtension(plain).Length)] + Path.GetExtension(plain);
    }
}
