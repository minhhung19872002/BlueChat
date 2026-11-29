using System.Text.Json;
using System.Text.RegularExpressions;

namespace BlueChat.IntegrationTests;

/// <summary>Every error code the server can return has an English and a Vietnamese title (spec §0.2), so no client ever
/// shows a raw code.</summary>
public sealed partial class ErrorCodeCatalogTests
{
    [GeneratedRegex("""AppException\.(?:NotFound|Forbidden|Conflict|BadRequest)\("(?<code>[a-z_]+)"\)|WithErrorCode\("(?<code>[a-z_]+)"\)""")]
    private static partial Regex CodePattern();

    [Theory]
    [InlineData("en")]
    [InlineData("vi")]
    public void Every_error_code_in_the_server_code_has_a_title(string language)
    {
        var root = RepositoryRoot();
        var codes = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(path => CodePattern().Matches(File.ReadAllText(path)).Select(match => match.Groups["code"].Value))
            .ToHashSet();
        codes.Should().NotBeEmpty();

        using var resource = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(root, "src", "BlueChat.Infrastructure", "Localization", "Resources", $"{language}.json")));
        var keys = resource.RootElement.EnumerateObject().Select(property => property.Name).ToHashSet();
        codes.Where(code => !keys.Contains("error." + code)).Should().BeEmpty();
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "BlueChat.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("BlueChat.slnx not found above the test output directory.");
    }
}
