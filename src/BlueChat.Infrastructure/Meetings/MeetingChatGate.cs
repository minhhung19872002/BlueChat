using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Infrastructure.Meetings;

/// <summary>
/// The meeting option "chat" (T-148, T-156): On, only while the meeting is on (its room is open), or Off. Applies to every
/// message written into a meeting's chat; reading the history stays open to its people.
/// </summary>
public static class MeetingChatGate
{
    public static async Task RequireOpenAsync(BlueChatDbContext db, Guid conversationId, CancellationToken ct,
        Policies.IPolicyResolver? policies = null, Guid? writer = null)
    {
        var options = await db.Meetings.AsNoTracking().Where(m => m.ConversationId == conversationId).Select(m => m.Options).FirstOrDefaultAsync(ct);
        if (options is null)
        {
            return; // not a meeting's chat
        }

        // The writer's meeting policy without meeting chat (T-623).
        if (policies is not null && writer is { } userId && !(await policies.MeetingAsync(userId, ct)).MeetingChatEnabled)
        {
            throw AppException.Forbidden("meeting_chat_disabled");
        }

        switch (ChatSetting(options))
        {
            case "off":
                throw AppException.Forbidden("meeting_chat_off");
            case "inmeetingonly" when !await db.Calls.AnyAsync(c => c.ConversationId == conversationId && c.State != CallState.Ended, ct):
                throw AppException.Forbidden("meeting_chat_closed");
        }
    }

    /// <summary>The "chat" option as stored by the meeting options (camelCase JSON, enum by name); missing means On.</summary>
    private static string ChatSetting(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("chat", out var chat)
                && chat.ValueKind == JsonValueKind.String ? chat.GetString()!.ToLowerInvariant() : "on";
        }
        catch (JsonException)
        {
            return "on";
        }
    }
}
