using System.Globalization;

namespace BlueChat.Infrastructure.Common;

/// <summary>CSV cells as spreadsheets read them safely (RFC 4180 quoting; no formula injection).</summary>
public static class CsvCells
{
    /// <summary>Quoted when it holds a comma, quote, line break or edge space.</summary>
    public static string Field(string? value) => value is null ? "" : value.IndexOfAny([',', '"', '\n', '\r']) >= 0 || value.StartsWith(' ') || value.EndsWith(' ')
        ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;

    /// <summary>Text from people: a cell starting with = + - @ would run as a formula (CSV injection), a leading apostrophe keeps it text.</summary>
    public static string Text(string? value) =>
        Field(value is { Length: > 0 } && "=+-@\t\r".Contains(value[0], StringComparison.Ordinal) ? "'" + value : value ?? "");

    /// <summary>UTC, ISO 8601.</summary>
    public static string Time(DateTimeOffset? at) => at?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) ?? "";
}
