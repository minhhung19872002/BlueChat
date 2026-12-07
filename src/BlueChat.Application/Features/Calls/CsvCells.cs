using System.Globalization;

namespace BlueChat.Application.Features.Calls;

/// <summary>Cells of the CSV files BlueChat exports (attendance, Q&amp;A): quoted when needed, and safe to open in a spreadsheet.</summary>
internal static class CsvCells
{
    /// <summary>Quotes a value holding a comma, quote, line break or edge spaces (RFC 4180).</summary>
    public static string Field(string? value) => value is null ? "" : value.IndexOfAny([',', '"', '\n', '\r']) >= 0 || value.StartsWith(' ') || value.EndsWith(' ')
        ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;

    /// <summary>A cell starting with = + - @ would be run as a formula by spreadsheets (CSV injection): a leading apostrophe keeps it text.</summary>
    public static string Text(string? value) => Field(value is { Length: > 0 } && "=+-@\t\r".Contains(value[0], StringComparison.Ordinal) ? "'" + value : value ?? "");

    public static string Time(DateTimeOffset? at) => at?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) ?? "";
}
