using System.Net;
using System.Text.Json;
using BlueChat.Infrastructure.Common;
using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using BlueChat.Infrastructure.Realtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace BlueChat.Infrastructure.Chat;

/// <summary>The sole write path for chat.messages: it allocates a server sequence for new messages and a change number
/// for every create, edit, delete, restore and reaction, makes client retries idempotent, commits first, then notifies
/// open sessions. Clients recover from any missed realtime event through the sequence and change APIs.</summary>
public interface IMessageStore
{
    Task<StoredMessage> StoreAsync(StoreMessageRequest request, CancellationToken ct = default);

    /// <summary>Writes a system message and, in the same transaction, the state change it reports. <paramref name="apply"/>
    /// receives the allocated sequence and changes tracked entities of the shared unit of work; it must not save.</summary>
    Task<StoredMessage> StoreSystemAsync(Guid conversationId, SystemEvent systemEvent, Func<long, Task> apply,
        CancellationToken ct = default);

    /// <summary>Replaces the body of the caller's own text message and keeps the previous body as a version.</summary>
    Task<StoredMessage> EditAsync(Guid conversationId, Guid messageId, string bodyText, CancellationToken ct = default);

    /// <summary>Deletes (<paramref name="deleted"/> true) or restores the caller's own text message.</summary>
    Task<StoredMessage> SetDeletedAsync(Guid conversationId, Guid messageId, bool deleted, CancellationToken ct = default);

    /// <summary>Adds or removes one emoji reaction of the caller; repeating either is a no-op.</summary>
    Task<StoredMessage> SetReactionAsync(Guid conversationId, Guid messageId, string emoji, bool present, CancellationToken ct = default);
}

/// <summary>Payload of a system message. <c>Type</c> is one of <see cref="SystemEventTypes"/>.</summary>
public sealed record SystemEvent(string Type, Guid ActorId, IReadOnlyList<Guid> UserIds, string? Title = null);

public static class SystemEventTypes
{
    public const string MembersAdded = "members.added";
    public const string MemberRemoved = "member.removed";
    public const string MemberLeft = "member.left";
    public const string Renamed = "conversation.renamed";
}

public static class MessageLimits
{
    /// <summary>Microsoft: "add up to 20 reactions per message"
    /// (support.microsoft.com/en-us/office/like-or-react-to-messages-834681bf-ad45-4c12-a384-82db7208d5c8, read 2026-11-29),
    /// counted per person.</summary>
    public const int MaxReactionsPerPersonAndMessage = 20;
}

public sealed record StoreMessageRequest(Guid ConversationId, Guid ClientMessageId, string BodyText, MessageImportance Importance);

public sealed record ReactionSummary(string Emoji, IReadOnlyList<Guid> UserIds);

/// <summary>A message as members see it. A deleted message keeps its place with an empty body and no reactions.</summary>
public sealed record StoredMessage(
    Guid Id,
    Guid ConversationId,
    long Sequence,
    long ChangeSequence,
    Guid SenderId,
    Guid ClientMessageId,
    MessageKind Kind,
    string BodyHtml,
    string BodyText,
    MessageImportance Importance,
    SystemEvent? Event,
    IReadOnlyList<ReactionSummary> Reactions,
    DateTimeOffset SentAt,
    DateTimeOffset? EditedAt,
    bool IsDeleted);

public sealed class MessageStore(
    BlueChatDbContext db,
    ICurrentUser currentUser,
    IUserEventPublisher events,
    IPolicyResolver policies,
    TimeProvider clock) : IMessageStore
{
    public async Task<StoredMessage> StoreAsync(StoreMessageRequest request, CancellationToken ct = default)
    {
        await RequireActiveMemberAsync(request.ConversationId, ct);

        var replay = await FindReplayAsync(request.ClientMessageId, ct);
        if (replay is not null)
        {
            return EnsureSameConversation(replay, request.ConversationId);
        }

        var sentAt = clock.GetUtcNow();
        ChatMessage message;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            try
            {
                var (sequence, change) = await AllocateSequenceAsync(request.ConversationId, sentAt, ct);
                message = new ChatMessage
                {
                    ConversationId = request.ConversationId,
                    Sequence = sequence,
                    ChangeSequence = change,
                    SenderId = currentUser.UserId,
                    ClientMessageId = request.ClientMessageId,
                    BodyText = request.BodyText,
                    BodyHtml = ToSafeHtml(request.BodyText),
                    Importance = request.Importance,
                };
                db.Messages.Add(message);
                await db.SaveChangesAsync(ct);
                // A hidden chat comes back for everyone "until someone posts a new message to it" (Microsoft support,
                // hide-unhide-mute-add-a-chat-to-favorites-or-mark-a-chat-as-unread-in-microsoft-teams, read 2026-11-29).
                await db.ConversationMembers.Where(member => member.ConversationId == request.ConversationId && member.Hidden)
                    .ExecuteUpdateAsync(update => update.SetProperty(member => member.Hidden, false)
                        .SetProperty(member => member.UpdatedAt, sentAt).SetProperty(member => member.UpdatedBy, currentUser.UserId), ct);
                await transaction.CommitAsync(ct);
            }
            catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error))
            {
                await transaction.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                replay = await FindReplayAsync(request.ClientMessageId, ct);
                if (replay is not null)
                {
                    return EnsureSameConversation(replay, request.ConversationId);
                }

                throw;
            }
        }

        var stored = MessageViews.ToStored(message, []);
        await PublishAsync(stored, "chat.message.created", ct);
        return stored;
    }

    public async Task<StoredMessage> StoreSystemAsync(Guid conversationId, SystemEvent systemEvent, Func<long, Task> apply,
        CancellationToken ct = default)
    {
        var sentAt = clock.GetUtcNow();
        ChatMessage message;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var (sequence, change) = await AllocateSequenceAsync(conversationId, sentAt, ct);
            await apply(sequence);
            message = new ChatMessage
            {
                ConversationId = conversationId,
                Sequence = sequence,
                ChangeSequence = change,
                SenderId = currentUser.UserId,
                ClientMessageId = Guid.CreateVersion7(),
                Kind = MessageKind.System,
                BodyText = string.Empty,
                BodyHtml = string.Empty,
                EventData = JsonSerializer.Serialize(systemEvent, MessageViews.EventJson),
            };
            db.Messages.Add(message);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        var stored = MessageViews.ToStored(message, []);
        await PublishAsync(stored, "chat.message.created", ct);
        return stored;
    }

    public async Task<StoredMessage> EditAsync(Guid conversationId, Guid messageId, string bodyText, CancellationToken ct = default)
    {
        if (!(await policies.MessagingAsync(currentUser.UserId, ct)).AllowEditSentMessages)
        {
            throw AppException.Forbidden("policy_denied");
        }

        return await ChangeAsync(conversationId, messageId, async (message, _) =>
        {
            RequireOwnText(message);
            if (message.DeletedAt is not null)
            {
                throw AppException.Conflict("message_deleted");
            }

            if (message.BodyText == bodyText)
            {
                return false;
            }

            var versions = await db.MessageVersions.CountAsync(version => version.MessageId == message.Id, ct);
            db.MessageVersions.Add(new MessageVersion
            {
                MessageId = message.Id,
                Version = versions + 1,
                BodyHtml = message.BodyHtml,
                BodyText = message.BodyText,
            });
            message.BodyText = bodyText;
            message.BodyHtml = ToSafeHtml(bodyText);
            message.EditedAt = clock.GetUtcNow();
            return true;
        }, ct);
    }

    public async Task<StoredMessage> SetDeletedAsync(Guid conversationId, Guid messageId, bool deleted, CancellationToken ct = default)
    {
        if (!(await policies.MessagingAsync(currentUser.UserId, ct)).AllowDeleteSentMessages)
        {
            throw AppException.Forbidden("policy_denied");
        }

        return await ChangeAsync(conversationId, messageId, (message, _) =>
        {
            RequireOwnText(message);
            if ((message.DeletedAt is not null) == deleted)
            {
                return Task.FromResult(false);
            }

            message.DeletedAt = deleted ? clock.GetUtcNow() : null;
            return Task.FromResult(true);
        }, ct);
    }

    public async Task<StoredMessage> SetReactionAsync(Guid conversationId, Guid messageId, string emoji, bool present,
        CancellationToken ct = default) => await ChangeAsync(conversationId, messageId, async (message, _) =>
    {
        if (message.DeletedAt is not null || message.Kind != MessageKind.Text)
        {
            throw AppException.BadRequest("reaction_not_allowed");
        }

        var mine = await db.Reactions.Where(reaction => reaction.MessageId == message.Id && reaction.UserId == currentUser.UserId)
            .ToListAsync(ct);
        var existing = mine.FirstOrDefault(reaction => reaction.Emoji == emoji);
        if (present)
        {
            if (existing is not null)
            {
                return false;
            }

            if (mine.Count >= MessageLimits.MaxReactionsPerPersonAndMessage)
            {
                throw AppException.BadRequest("reaction_limit");
            }

            db.Reactions.Add(new Reaction { MessageId = message.Id, ConversationId = conversationId, UserId = currentUser.UserId, Emoji = emoji });
            return true;
        }

        if (existing is null)
        {
            return false;
        }

        existing.DeletedAt = clock.GetUtcNow();
        return true;
    }, ct);

    /// <summary>Locks the conversation by allocating a change number, then applies <paramref name="change"/> to a message
    /// the caller may see. When it reports a change, the message takes the new number, the change commits and readers are
    /// notified; otherwise the transaction rolls back and the current state is returned.</summary>
    private async Task<StoredMessage> ChangeAsync(Guid conversationId, Guid messageId,
        Func<ChatMessage, long, Task<bool>> change, CancellationToken ct)
    {
        var member = await RequireActiveMemberAsync(conversationId, ct);
        ChatMessage message;
        bool changed;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var changeSequence = await AllocateChangeAsync(conversationId, ct);
            message = await db.Messages.FirstOrDefaultAsync(item => item.Id == messageId && item.ConversationId == conversationId
                    && item.Sequence >= member.HistoryFromSequence, ct)
                ?? throw AppException.NotFound("message_not_found");
            changed = await change(message, changeSequence);
            if (changed)
            {
                message.ChangeSequence = changeSequence;
                message.UpdatedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            else
            {
                await transaction.RollbackAsync(ct);
            }
        }

        var stored = (await MessageViews.LoadAsync(db, [message], ct))[0];
        if (changed)
        {
            await PublishAsync(stored, "chat.message.updated", ct);
        }

        return stored;
    }

    private void RequireOwnText(ChatMessage message)
    {
        if (message.SenderId != currentUser.UserId || message.Kind != MessageKind.Text)
        {
            throw AppException.Forbidden("message_not_own");
        }
    }

    private async Task<ConversationMember> RequireActiveMemberAsync(Guid conversationId, CancellationToken ct) =>
        await db.ConversationMembers.AsNoTracking().FirstOrDefaultAsync(member => member.ConversationId == conversationId
            && member.UserId == currentUser.UserId && member.LeftAt == null, ct)
        ?? throw AppException.NotFound("conversation_not_found");

    private async Task<StoredMessage?> FindReplayAsync(Guid clientMessageId, CancellationToken ct)
    {
        var existing = await db.Messages.AsNoTracking().FirstOrDefaultAsync(message =>
            message.SenderId == currentUser.UserId && message.ClientMessageId == clientMessageId, ct);
        return existing is null ? null : (await MessageViews.LoadAsync(db, [existing], ct))[0];
    }

    private static StoredMessage EnsureSameConversation(StoredMessage existing, Guid conversationId)
    {
        if (existing.ConversationId != conversationId)
        {
            throw AppException.Conflict("client_message_reused");
        }

        return existing;
    }

    /// <summary>Allocates the next message sequence and change number; the UPDATE locks the conversation row until commit.</summary>
    private async Task<(long Sequence, long Change)> AllocateSequenceAsync(Guid conversationId, DateTimeOffset sentAt, CancellationToken ct)
    {
        await using var command = await ConversationCommandAsync(conversationId, """
            UPDATE chat.conversations
            SET next_sequence = next_sequence + 1,
                next_change_sequence = next_change_sequence + 1,
                last_message_at = @now,
                updated_at = @now,
                updated_by = @user_id
            WHERE id = @conversation_id
              AND tenant_id = @tenant_id
              AND deleted_at IS NULL
            RETURNING next_sequence - 1, next_change_sequence - 1;
            """, sentAt, ct);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            throw AppException.NotFound("conversation_not_found");
        }

        return (reader.GetInt64(0), reader.GetInt64(1));
    }

    private async Task<long> AllocateChangeAsync(Guid conversationId, CancellationToken ct)
    {
        await using var command = await ConversationCommandAsync(conversationId, """
            UPDATE chat.conversations
            SET next_change_sequence = next_change_sequence + 1
            WHERE id = @conversation_id
              AND tenant_id = @tenant_id
              AND deleted_at IS NULL
            RETURNING next_change_sequence - 1;
            """, clock.GetUtcNow(), ct);
        var value = await command.ExecuteScalarAsync(ct);
        if (value is null || value is DBNull)
        {
            throw AppException.NotFound("conversation_not_found");
        }

        return Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private async Task<System.Data.Common.DbCommand> ConversationCommandAsync(Guid conversationId, string sql, DateTimeOffset now,
        CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = sql;
        AddParameter(command, "@now", now);
        AddParameter(command, "@user_id", currentUser.UserId);
        AddParameter(command, "@conversation_id", conversationId);
        AddParameter(command, "@tenant_id", currentUser.TenantId);
        return command;
    }

    private async Task PublishAsync(StoredMessage message, string type, CancellationToken ct)
    {
        // Everyone who may read this sequence, including a member removed by this very message.
        var recipients = await db.ConversationMembers.AsNoTracking()
            .Where(member => member.ConversationId == message.ConversationId
                && (member.LeftAt == null || member.HistoryToSequence >= message.Sequence)
                && member.HistoryFromSequence <= message.Sequence)
            .Select(member => member.UserId)
            .ToListAsync(ct);
        var payload = JsonSerializer.SerializeToElement(new { conversationId = message.ConversationId, message });
        foreach (var recipientId in recipients)
        {
            await events.PublishAsync(new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, recipientId, type,
                payload, clock.GetUtcNow()), ct);
        }
    }

    private static void AddParameter(System.Data.Common.DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static string ToSafeHtml(string text) => WebUtility.HtmlEncode(text).Replace("\r\n", "\n", StringComparison.Ordinal)
        .Replace("\r", "\n", StringComparison.Ordinal).Replace("\n", "<br />", StringComparison.Ordinal);
}

/// <summary>Turns message rows into what members may see: deleted bodies blanked, reactions grouped by emoji.</summary>
public static class MessageViews
{
    internal static readonly JsonSerializerOptions EventJson = new(JsonSerializerDefaults.Web);

    public static SystemEvent? ReadEvent(string? eventData) =>
        eventData is null ? null : JsonSerializer.Deserialize<SystemEvent>(eventData, EventJson);

    public static async Task<IReadOnlyList<StoredMessage>> LoadAsync(BlueChatDbContext db, IReadOnlyList<ChatMessage> messages,
        CancellationToken ct)
    {
        var ids = messages.Select(message => message.Id).ToArray();
        var reactions = ids.Length == 0 ? [] : await db.Reactions.AsNoTracking().Where(reaction => ids.Contains(reaction.MessageId))
            .OrderBy(reaction => reaction.CreatedAt).ThenBy(reaction => reaction.Id).ToListAsync(ct);
        var byMessage = reactions.ToLookup(reaction => reaction.MessageId);
        return messages.Select(message => ToStored(message, byMessage[message.Id]
            .GroupBy(reaction => reaction.Emoji)
            .Select(group => new ReactionSummary(group.Key, group.Select(reaction => reaction.UserId).ToList()))
            .ToList())).ToList();
    }

    internal static StoredMessage ToStored(ChatMessage message, IReadOnlyList<ReactionSummary> reactions)
    {
        var deleted = message.DeletedAt is not null;
        return new StoredMessage(message.Id, message.ConversationId, message.Sequence, message.ChangeSequence, message.SenderId,
            message.ClientMessageId, message.Kind, deleted ? string.Empty : message.BodyHtml, deleted ? string.Empty : message.BodyText,
            message.Importance, ReadEvent(message.EventData), deleted ? [] : reactions, message.CreatedAt, message.EditedAt, deleted);
    }
}
