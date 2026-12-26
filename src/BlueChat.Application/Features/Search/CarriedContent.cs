using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Search;

/// <summary>A forwarded copy as a message stores it (<c>ForwardedMessage</c>), only what searches read.</summary>
public sealed record CarriedCopy(Guid SenderId, DateTimeOffset SentAt, string? BodyText, string? SenderName = null, string? Subject = null)
{
    public static IReadOnlyList<CarriedCopy> Read(string? json) =>
        json is null ? [] : JsonSerializer.Deserialize<List<CarriedCopy>>(json, JsonSerializerOptions.Web) ?? [];
}

/// <summary>
/// The words a message carries beside its own text (BUG-301, BUG-302): forwarded copies (text, writer, subject), a card, a poll's question
/// and answers, a channel post's subject. Only what readers are shown matches, never how it is stored. Callers decide who may read what: these
/// queries narrow nothing themselves. They read the few messages that carry something; keep them out of an <c>OR</c> with the message's own
/// text (use a union of ids), or that text's trigram index is not used.
/// </summary>
public static class CarriedContent
{
    // The words are read as one JSON array in text form, not through EXISTS over its elements: PostgreSQL guesses a thousand elements each time,
    // and with such a guess it reads the whole table and compiles the query (seconds instead of milliseconds on 600,000 messages).
    // In that text a line break becomes a space, a backslash the character U+0001 and a quote \" (see InJson), so words never match across
    // two elements or inside an escape.

    /// <summary>Messages with a forwarded copy or a card that has the words of <paramref name="query"/>.</summary>
    public static IQueryable<ChatMessage> InCopiesAndCards(BlueChatDbContext db, string query)
    {
        var pattern = InJson(query);
        return db.Messages.FromSql($$"""
            SELECT m.* FROM chat.messages AS m
            WHERE (m.forwarded_from IS NOT NULL AND chat.bc_fold(replace(replace(replace(replace(
                    jsonb_path_query_array(m.forwarded_from, '$[*].keyvalue() ? (@.key == "bodyText" || @.key == "subject" || @.key == "senderName").value')::text,
                    '\\', chr(1)), '\n', ' '), '\r', ' '), '\t', ' ')) LIKE chat.bc_fold({{pattern}}) ESCAPE '\')
               OR (m.card IS NOT NULL AND chat.bc_fold(replace(replace(replace(replace((
                    jsonb_path_query_array(m.card, 'strict $.** ? (exists(@.type)).keyvalue() ? (@.key like_regex "^(text|title|label|altText|fallbackText)$").value')
                    || jsonb_path_query_array(m.card, 'strict $.** ? (@.type == "FactSet").facts[*].*')
                    || jsonb_path_query_array(m.card, 'strict $.** ? (@.type == "Input.ChoiceSet").choices[*].title'))::text,
                    '\\', chr(1)), '\n', ' '), '\r', ' '), '\t', ' ')) LIKE chat.bc_fold({{pattern}}) ESCAPE '\')
            """);
    }

    /// <summary>Messages with a copy made before copies kept the writer's name, by the name that writer has now.</summary>
    public static IQueryable<ChatMessage> InCopiesByWriter(BlueChatDbContext db, Guid tenantId, string query)
    {
        var pattern = LikePattern.Contains(query);
        return db.Messages.FromSql($$"""
            SELECT m.* FROM chat.messages AS m
            WHERE m.forwarded_from IS NOT NULL AND jsonb_exists_any(
                jsonb_path_query_array(m.forwarded_from, '$[*] ? (!exists(@.senderName) || @.senderName == null).senderId'),
                ARRAY(SELECT u.id::text FROM org.users_cache AS u WHERE u.tenant_id = {{tenantId}} AND chat.bc_fold(u.display_name) LIKE chat.bc_fold({{pattern}}) ESCAPE '\'))
            """);
    }

    /// <summary>Polls whose question or an answer has the words.</summary>
    public static IQueryable<Poll> Polls(BlueChatDbContext db, string query)
    {
        var (own, json) = (LikePattern.Contains(query), InJson(query));
        return db.Polls.FromSql($$"""
            SELECT p.* FROM chat.polls AS p
            WHERE chat.bc_fold(p.question) LIKE chat.bc_fold({{own}}) ESCAPE '\'
               OR chat.bc_fold(replace(replace(replace(replace(jsonb_path_query_array(p.options, '$[*].text')::text,
                    '\\', chr(1)), '\n', ' '), '\r', ' '), '\t', ' ')) LIKE chat.bc_fold({{json}}) ESCAPE '\'
            """);
    }

    private static string InJson(string query) =>
        LikePattern.Contains(query.Replace("\\", "\u0001", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal));

    /// <summary>Channel posts (their conversations) whose subject has the words.</summary>
    public static IQueryable<Conversation> Subjects(IQueryable<Conversation> conversations, string pattern) =>
        conversations.Where(c => c.Type == ConversationType.ChannelThread && c.Title != null
            && EF.Functions.Like(BlueChatDbContext.Fold(c.Title), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter));

    /// <summary>The words a stored card shows, the same ones <see cref="InCopiesAndCards"/> looks at.</summary>
    public static IReadOnlyList<string> CardWords(string? card)
    {
        var words = new List<string>();
        if (card is not null)
        {
            using var document = JsonDocument.Parse(card);
            Collect(document.RootElement, words);
        }

        return words;
    }

    private static void Collect(JsonElement at, List<string> words)
    {
        if (at.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in at.EnumerateArray())
            {
                Collect(item, words);
            }
        }
        else if (at.ValueKind == JsonValueKind.Object)
        {
            var type = at.TryGetProperty("type", out var named) && named.ValueKind == JsonValueKind.String ? named.GetString() : null;
            foreach (var property in at.EnumerateObject())
            {
                if (type is not null && property.Value.ValueKind == JsonValueKind.String
                    && (property.Name is "text" or "title" or "label" or "altText" or "fallbackText"))
                {
                    Add(property.Value);
                }
                else if ((type, property.Name) is ("FactSet", "facts") or ("Input.ChoiceSet", "choices"))
                {
                    foreach (var pair in property.Value.EnumerateArray())
                    {
                        Add(pair.GetProperty("title"));
                        if (type == "FactSet")
                        {
                            Add(pair.GetProperty("value"));
                        }
                    }
                }
                else if (property.Name != "data")
                {
                    Collect(property.Value, words);
                }
            }
        }

        void Add(JsonElement word)
        {
            if (word.GetString() is { Length: > 0 } text)
            {
                words.Add(text);
            }
        }
    }
}
