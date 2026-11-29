namespace BlueChat.Infrastructure.Persistence;

/// <summary>LIKE patterns built from user input, where the input is literal text: <c>%</c>, <c>_</c> and the escape
/// character match themselves. Use with <see cref="EscapeCharacter"/> as the LIKE escape.</summary>
public static class LikePattern
{
    public const string EscapeCharacter = "\\";

    public static string Contains(string text) =>
        "%" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal) + "%";
}
