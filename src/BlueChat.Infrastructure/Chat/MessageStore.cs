using System.Net;
using System.Text.Json;
using BlueChat.Infrastructure.Common;
using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace BlueChat.Infrastructure.Chat;

/// <summary>The sole write path for chat.messages: it allocates a server sequence, makes client retries idempotent,
/// commits first, then notifies open sessions. Clients recover from any missed realtime event through the sequence API.</summary>
public interface IMessageStore
{
    Task<StoredMessage> StoreAsync(StoreMessageRequest request, CancellationToken ct = default);

    /// <summary>Writes a system message and, in the same transaction, the state change it reports. <paramref name="apply"/>
    /// receives the allocated sequence and changes tracked entities of the shared unit of work; it must not save.</summary>
    Task<StoredMessage> StoreSystemAsync(Guid conversationId, SystemEvent systemEvent, Func<long, Task> apply,
        CancellationToken ct = default);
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

public sealed record StoreMessageRequest(Guid ConversationId, Guid ClientMessageId, string BodyText, MessageImportance Importance);

public sealed record StoredMessage(
    Guid Id,
    Guid ConversationId,
    long Sequence,
    Guid SenderId,
    Guid ClientMessageId,
    MessageKind Kind,
    string BodyHtml,
    string BodyText,
    MessageImportance Importance,
    SystemEvent? Event,
    DateTimeOffset SentAt);

public sealed class MessageStore(
    BlueChatDbContext db,
    ICurrentUser currentUser,
    IUserEventPublisher events,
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
                var sequence = await AllocateSequenceAsync(request.ConversationId, sentAt, ct);
                message = new ChatMessage
                {
                    ConversationId = request.ConversationId,
                    Sequence = sequence,
                    SenderId = currentUser.UserId,
                    ClientMessageId = request.ClientMessageId,
                    BodyText = request.BodyText,
                    BodyHtml = ToSafeHtml(request.BodyText),
                    Importance = request.Importance,
                };
                db.Messages.Add(message);
                await db.SaveChangesAsync(ct);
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

        var stored = ToStoredMessage(message);
        await PublishCreatedAsync(stored, ct);
        return stored;
    }

    public async Task<StoredMessage> StoreSystemAsync(Guid conversationId, SystemEvent systemEvent, Func<long, Task> apply,
        CancellationToken ct = default)
    {
        var sentAt = clock.GetUtcNow();
        ChatMessage message;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var sequence = await AllocateSequenceAsync(conversationId, sentAt, ct);
            await apply(sequence);
            message = new ChatMessage
            {
                ConversationId = conversationId,
                Sequence = sequence,
                SenderId = currentUser.UserId,
                ClientMessageId = Guid.CreateVersion7(),
                Kind = MessageKind.System,
                BodyText = string.Empty,
                BodyHtml = string.Empty,
                EventData = JsonSerializer.Serialize(systemEvent, EventJson),
            };
            db.Messages.Add(message);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        var stored = ToStoredMessage(message);
        await PublishCreatedAsync(stored, ct);
        return stored;
    }

    private async Task RequireActiveMemberAsync(Guid conversationId, CancellationToken ct)
    {
        var isMember = await db.ConversationMembers.AnyAsync(member => member.ConversationId == conversationId
            && member.UserId == currentUser.UserId && member.LeftAt == null, ct);
        if (!isMember)
        {
            throw AppException.NotFound("conversation_not_found");
        }
    }

    private async Task<StoredMessage?> FindReplayAsync(Guid clientMessageId, CancellationToken ct)
    {
        var existing = await db.Messages.AsNoTracking().FirstOrDefaultAsync(message =>
            message.SenderId == currentUser.UserId && message.ClientMessageId == clientMessageId, ct);
        return existing is null ? null : ToStoredMessage(existing);
    }

    private static StoredMessage EnsureSameConversation(StoredMessage existing, Guid conversationId)
    {
        if (existing.ConversationId != conversationId)
        {
            throw AppException.Conflict("client_message_reused");
        }

        return existing;
    }

    private async Task<long> AllocateSequenceAsync(Guid conversationId, DateTimeOffset sentAt, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = """
            UPDATE chat.conversations
            SET next_sequence = next_sequence + 1,
                last_message_at = @sent_at,
                updated_at = @sent_at,
                updated_by = @sender_id
            WHERE id = @conversation_id
              AND tenant_id = @tenant_id
              AND deleted_at IS NULL
            RETURNING next_sequence - 1;
            """;
        AddParameter(command, "@sent_at", sentAt);
        AddParameter(command, "@sender_id", currentUser.UserId);
        AddParameter(command, "@conversation_id", conversationId);
        AddParameter(command, "@tenant_id", currentUser.TenantId);
        var value = await command.ExecuteScalarAsync(ct);
        if (value is null || value is DBNull)
        {
            throw AppException.NotFound("conversation_not_found");
        }

        return Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private async Task PublishCreatedAsync(StoredMessage message, CancellationToken ct)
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
            await events.PublishAsync(new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, recipientId, "chat.message.created",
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

    internal static readonly JsonSerializerOptions EventJson = new(JsonSerializerDefaults.Web);

    public static SystemEvent? ReadEvent(string? eventData) =>
        eventData is null ? null : JsonSerializer.Deserialize<SystemEvent>(eventData, EventJson);

    private static StoredMessage ToStoredMessage(ChatMessage message) => new(
        message.Id, message.ConversationId, message.Sequence, message.SenderId, message.ClientMessageId, message.Kind,
        message.BodyHtml, message.BodyText, message.Importance, ReadEvent(message.EventData), message.CreatedAt);

    private static string ToSafeHtml(string text) => WebUtility.HtmlEncode(text).Replace("\r\n", "\n", StringComparison.Ordinal)
        .Replace("\r", "\n", StringComparison.Ordinal).Replace("\n", "<br />", StringComparison.Ordinal);
}
