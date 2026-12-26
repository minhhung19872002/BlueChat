using System.Globalization;
using System.Text;
using BlueChat.Domain;

namespace BlueChat.Infrastructure.Meetings;

/// <summary>One answer in an iTIP REPLY: to the whole meeting, or to the occurrence named by <c>Occurrence</c> (its original start, UTC). A COUNTER
/// (T-1010) has the time it asks for too.</summary>
public sealed record ICalendarAnswer(string Uid, int Sequence, DateTimeOffset Stamp, string Attendee, MeetingResponse Response, DateTimeOffset? Occurrence,
    (DateTimeOffset StartAt, DateTimeOffset EndAt)? Proposed = null);

/// <summary>
/// Reads the REPLY (RFC 5546 §3.2.3) a calendar app sends the organiser when its Accept, Tentative or Decline button is pressed. Only what an answer
/// needs is read: UID, SEQUENCE, DTSTAMP, RECURRENCE-ID and the one ATTENDEE with its PARTSTAT. ORGANIZER is not asked for, as Outlook leaves it out
/// (MS-OXCICAL, "Attendee's Meeting Acceptance"). Another time comes as a COUNTER (RFC 5546 §3.2.7, T-1010), with
/// "exactly one ATTENDEE property and exactly one such PARTSTAT parameter" (MS-OXCICAL "Property: METHOD", read 2026-12-27) and the time asked for in
/// DTSTART and DTEND ("If the item is a counter proposal, this is the proposed start time of the meeting", "Property: DTSTART"). Anything else is a
/// <see cref="FormatException"/>.
/// </summary>
public static class ICalendarReply
{
    public const int MaxLength = 256 * 1024;

    /// <summary>A reply to a series may answer some of its occurrences too, each in its own VEVENT.</summary>
    public const int MaxAnswers = 50;

    private sealed record Line(string Name, IReadOnlyDictionary<string, string> Parameters, string Value);

    /// <param name="zone">The meeting's time zone: for a RECURRENCE-ID whose TZID is a name only the sender's calendar knows.</param>
    public static IReadOnlyList<ICalendarAnswer> Read(string text, TimeZoneInfo zone)
    {
        if (text.Length > MaxLength)
        {
            throw new FormatException("The calendar is too long.");
        }

        var open = new Stack<string>();
        string? method = null;
        var events = new List<List<Line>>();
        var current = new List<Line>();
        foreach (var raw in Unfold(text))
        {
            var line = Parse(raw);
            switch (line.Name)
            {
                case "BEGIN":
                    open.Push(line.Value.Trim().ToUpperInvariant());
                    if (open.Count > 8 || (open.Count == 1 && open.Peek() != "VCALENDAR"))
                    {
                        throw new FormatException("Not a calendar.");
                    }

                    if (InEvent(open))
                    {
                        current.Clear();
                    }

                    break;
                case "END":
                    if (open.Count == 0 || open.Peek() != line.Value.Trim().ToUpperInvariant())
                    {
                        throw new FormatException("Components are not closed in order.");
                    }

                    if (InEvent(open))
                    {
                        if (events.Count == MaxAnswers)
                        {
                            throw new FormatException("Too many events.");
                        }

                        events.Add([.. current]);
                    }

                    open.Pop();
                    break;
                case "METHOD" when open.Count == 1:
                    method = line.Value.Trim();
                    break;
                default:
                    // Not the properties of an alarm inside the event.
                    if (InEvent(open))
                    {
                        current.Add(line);
                    }

                    break;
            }
        }

        // METHOD may stand after the events, so they are read once it is known.
        var counter = string.Equals(method, "COUNTER", StringComparison.OrdinalIgnoreCase);
        if (open.Count != 0 || events.Count == 0 || (counter ? events.Count > 1 : !string.Equals(method, "REPLY", StringComparison.OrdinalIgnoreCase)))
        {
            throw new FormatException("Not a reply.");
        }

        return [.. events.Select(e => Answer(e, zone, counter))];
    }

    private static bool InEvent(Stack<string> open) => open.Count == 2 && open.Peek() == "VEVENT";

    private static ICalendarAnswer Answer(List<Line> lines, TimeZoneInfo zone, bool counter)
    {
        Line? One(string name)
        {
            var found = lines.Where(l => l.Name == name).Take(2).ToList();
            return found.Count == 2 ? throw new FormatException($"More than one {name}.") : found.FirstOrDefault();
        }

        var uid = One("UID")?.Value.Trim();
        var attendee = One("ATTENDEE");
        var stamp = One("DTSTAMP");
        if (string.IsNullOrEmpty(uid) || attendee is null || stamp is null)
        {
            throw new FormatException("UID, DTSTAMP and ATTENDEE are required.");
        }

        var address = attendee.Value.Trim();
        if (!address.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            throw new FormatException("The attendee is not an e-mail address.");
        }

        // SEQUENCE is 0 when left out (RFC 5545 §3.8.7.4).
        var sequence = 0;
        if (One("SEQUENCE") is { } revision && !int.TryParse(revision.Value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out sequence))
        {
            throw new FormatException("SEQUENCE is not a number.");
        }

        var response = attendee.Parameters.GetValueOrDefault("PARTSTAT")?.ToUpperInvariant() switch
        {
            "ACCEPTED" when !counter => MeetingResponse.Accepted,
            "TENTATIVE" => MeetingResponse.Tentative,
            "DECLINED" => MeetingResponse.Declined,
            _ => throw new FormatException("Not an answer."),
        };
        var occurrence = One("RECURRENCE-ID");
        if (occurrence?.Parameters.ContainsKey("RANGE") == true)
        {
            throw new FormatException("An answer to a part of the series.");
        }

        return new ICalendarAnswer(uid, sequence, Time(stamp, TimeZoneInfo.Utc), address[7..].Trim().ToLowerInvariant(), response,
            occurrence is null ? null : Time(occurrence, zone), counter ? Proposed(One("DTSTART"), One("DTEND"), One("DURATION"), zone) : null);
    }

    /// <summary>DTSTART with DTEND or DURATION, never both (§3.2.7).</summary>
    private static (DateTimeOffset StartAt, DateTimeOffset EndAt) Proposed(Line? start, Line? end, Line? duration, TimeZoneInfo zone)
    {
        if (start is null || end is null == duration is null)
        {
            throw new FormatException("A proposal needs its start and its end.");
        }

        var from = Time(start, zone);
        try
        {
            var to = end is not null ? Time(end, zone) : from + System.Xml.XmlConvert.ToTimeSpan(duration!.Value.Trim());
            return to > from ? (from, to) : throw new FormatException("A proposal ends before it starts.");
        }
        catch (Exception error) when (error is OverflowException or ArgumentOutOfRangeException)
        {
            throw new FormatException("DURATION is out of range.", error);
        }
    }

    /// <summary>A DATE (the start of that day in <paramref name="zone"/>), or a DATE-TIME (§3.3.5) in UTC: "…Z", or local to its TZID (an IANA or Windows name), or to <paramref name="zone"/>.</summary>
    private static DateTimeOffset Time(Line line, TimeZoneInfo zone)
    {
        var value = line.Value.Trim();
        // An occurrence of a meeting that lasts whole days is named by its date (§3.3.4, T-1008).
        if (DateOnly.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            return WholeDays.Begin(day, zone);
        }

        var utc = value.EndsWith('Z');
        if (!DateTime.TryParseExact(utc ? value[..^1] : value, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
        {
            throw new FormatException($"{line.Name} is not a time.");
        }

        if (utc)
        {
            return new DateTimeOffset(time, TimeSpan.Zero);
        }

        var local = line.Parameters.TryGetValue("TZID", out var id) && id.Length > 0 && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var named) ? named : zone;
        if (local.IsInvalidTime(time))
        {
            throw new FormatException($"{line.Name} is a time the zone skips.");
        }

        return new DateTimeOffset(time, local.GetUtcOffset(time)).ToUniversalTime();
    }

    /// <summary>§3.1: a line that starts with a space or a tab continues the one before it.</summary>
    private static IEnumerable<string> Unfold(string text)
    {
        StringBuilder? line = null;
        foreach (var part in text.Split('\n'))
        {
            var clean = part.TrimEnd('\r');
            if (line is not null && clean.Length > 0 && clean[0] is ' ' or '\t')
            {
                line!.Append(clean, 1, clean.Length - 1);
                continue;
            }

            if (line is { Length: > 0 })
            {
                yield return line.ToString();
            }

            line = new StringBuilder(clean.TrimStart('\uFEFF'));
        }

        if (line is { Length: > 0 })
        {
            yield return line.ToString();
        }
    }

    /// <summary><c>NAME;PARAM=value;PARAM="quoted: value":value</c>.</summary>
    private static Line Parse(string line)
    {
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var quoted = false;
        var start = 0;
        string? name = null;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"')
            {
                quoted = !quoted;
            }

            if (quoted || line[i] is not (';' or ':'))
            {
                continue;
            }

            var piece = line[start..i];
            if (name is null)
            {
                name = piece.Trim().ToUpperInvariant();
            }
            else if (piece.IndexOf('=') is > 0 and var equals)
            {
                parameters[piece[..equals].Trim()] = piece[(equals + 1)..].Trim().Trim('"');
            }

            start = i + 1;
            if (line[i] == ':')
            {
                return new Line(name, parameters, line[start..]);
            }
        }

        throw new FormatException("A line without a value.");
    }
}
