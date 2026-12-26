using System.Text.Json;
using System.Text.Json.Serialization;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.Infrastructure.Compliance;

/// <summary>
/// Lets through what no DLP policy covers (T-254, docs/00 D59), for messages and for files shared without one (BUG-343): refused with the
/// policies it breaks, or, where every one of them allows it, let through with the person's reason. Both are on record.
/// </summary>
public sealed class DlpGate(BlueChatDbContext db, DataLossPrevention dlp, ICurrentUser currentUser, AuditWriter audit, IServiceScopeFactory scopes, IObjectStore objects,
    BcSettings settings)
{
    public const int MaxReason = 500;

    private static readonly JsonSerializerOptions WithoutNulls = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>The text of a message on its way into a chat or a channel.</summary>
    public Task RequireMessageAsync(string text, bool channel, Guid conversationId, string? overrideReason, CancellationToken ct) =>
        RequireAsync(text, channel, conversationId, null, overrideReason, "dlp_blocked", "dlp_override_needed", ct);

    /// <summary>A file about to be shared where <paramref name="placeId"/> (a channel or a chat) says, under <paramref name="name"/>: judged as one
    /// sent in a message there, by what <see cref="AttachedFileText"/> reads of it.</summary>
    public async Task RequireFileAsync(FileItem content, string name, bool channel, Guid placeId, string? overrideReason, CancellationToken ct)
    {
        if (await db.DlpPolicies.AnyAsync(policy => policy.Enabled, ct)
            && await AttachedFileText.ReadAsync(objects, settings.FilesBucket, content.ObjectKey, name, content.ContentType, content.Size, ct) is { } text)
        {
            await RequireAsync(text, channel, placeId, content.Id, overrideReason, "file_dlp_blocked", "file_dlp_override_needed", ct);
        }
    }

    /// <summary>A file that is already shared gets other content or another name. One nobody has sent yet is judged when it is.</summary>
    public async Task RequireSharedFileAsync(FileItem file, FileItem content, string name, string? overrideReason, CancellationToken ct)
    {
        if (file.LibraryAt is not null || await db.Attachments.AnyAsync(attachment => attachment.FileId == file.Id, ct))
        {
            await RequireFileAsync(content, name, file.ChannelId is not null, file.ChannelId ?? file.ConversationId, overrideReason, ct);
        }
    }

    private async Task RequireAsync(string text, bool channel, Guid placeId, Guid? fileId, string? overrideReason, string blocked, string needed, CancellationToken ct)
    {
        var broken = await dlp.BrokenAsync(text, channel ? RetentionLocations.ChannelMessages : RetentionLocations.Chats, ct);
        if (broken.Count == 0)
        {
            return;
        }

        AuditEntry Entry(string action, AuditResult result, string? reason) => new(action, result, currentUser.IsResolved ? currentUser.TenantId : db.CurrentTenantId,
            currentUser.IsResolved ? currentUser.UserId : null, // a guest without an account has none (T-1001)
            Entity: "conversation", EntityId: placeId.ToString(), NewValueJson: JsonSerializer.Serialize(new { policies = broken.Select(p => new { p.Id, p.Name }), reason, fileId },
                WithoutNulls));

        // Every policy broken lets people override with a reason (T-254): ask for one, or send and keep a record of it.
        if (!broken.All(p => p.AllowOverride))
        {
            // A match for the compliance officers (T-254), as Purview lists DLP matches: who, where, which policies — never the
            // text itself. Written on its own connection, since the refusal rolls back whatever this request had begun.
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AuditWriter>().WriteAsync(Entry("dlp.blocked", AuditResult.Denied, null), CancellationToken.None);
            throw new AppException(422, blocked);
        }

        var reason = overrideReason?.Trim();
        if (reason is not { Length: > 0 and <= MaxReason })
        {
            throw new AppException(422, needed);
        }

        await audit.WriteAsync(Entry("dlp.override", AuditResult.Success, reason), ct);
    }
}
