using System.Globalization;
using System.Text.Json;

namespace BlueChat.Infrastructure.Push;

/// <summary>Quiet time (T-095). Microsoft Support "Quiet time in Microsoft Teams for mobile devices" (read 2026-11-30):
/// daily quiet hours and whole quiet days; "you won't receive sound or push notifications", the app still shows them,
/// "Your status is unaffected"; hours follow local time. BlueChat reads the person's settings document (quietHours and
/// timeZone) and holds pushes inside the window.</summary>
public static class QuietTime
{
    public static bool IsQuiet(string? settingsJson, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(settingsJson))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(settingsJson);
            var root = document.RootElement;
            if (!root.TryGetProperty("quietHours", out var quiet) || quiet.ValueKind != JsonValueKind.Object
                || !quiet.TryGetProperty("enabled", out var enabled) || enabled.ValueKind != JsonValueKind.True)
            {
                return false;
            }

            var zone = root.TryGetProperty("timeZone", out var tz) && tz.ValueKind == JsonValueKind.String
                && TimeZoneInfo.TryFindSystemTimeZoneById(tz.GetString()!, out var found) ? found : TimeZoneInfo.Utc;
            var local = TimeZoneInfo.ConvertTime(now, zone);
            if (quiet.TryGetProperty("days", out var days) && days.ValueKind == JsonValueKind.Array
                && days.EnumerateArray().Any(day => day.TryGetInt32(out var value) && value == (int)local.DayOfWeek))
            {
                return true;
            }

            if (!Time(quiet, "start", out var start) || !Time(quiet, "end", out var end) || start == end)
            {
                return false;
            }

            var time = TimeOnly.FromDateTime(local.DateTime);
            // A window past midnight (22:00–07:00) is quiet from the start until midnight and from midnight until the end.
            return start < end ? time >= start && time < end : time >= start || time < end;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool Time(JsonElement quiet, string name, out TimeOnly value)
    {
        value = default;
        return quiet.TryGetProperty(name, out var raw) && raw.ValueKind == JsonValueKind.String
            && TimeOnly.TryParseExact(raw.GetString(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    }
}
