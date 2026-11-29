using System.Text.Json;
using BlueChat.Application.Features.Chat;

namespace BlueChat.IntegrationTests;

/// <summary>The web emoji picker offers exactly what the server accepts: every entry of emojiData.json (generated from
/// Unicode's emoji-test.txt by scripts/gen-emoji-data.py) is one emoji to <see cref="Emoji.IsSingle"/>.</summary>
public sealed class EmojiCatalogTests
{
    [Fact]
    public void Every_emoji_the_picker_offers_is_accepted_as_a_reaction()
    {
        using var data = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "web", "src", "modules", "chat", "emojiData.json")));
        var emoji = data.RootElement.GetProperty("groups").EnumerateArray()
            .SelectMany(group => group.GetProperty("emoji").EnumerateArray().Select(entry => entry[0].GetString()!)).ToList();
        var toned = data.RootElement.GetProperty("groups").EnumerateArray()
            .SelectMany(group => group.GetProperty("emoji").EnumerateArray())
            .Where(entry => entry.GetArrayLength() == 3)
            .SelectMany(entry => entry[2].EnumerateArray().Select(variant => variant.GetString()!)).ToList();

        emoji.Should().HaveCountGreaterThan(1800);
        emoji.Should().OnlyHaveUniqueItems();
        emoji.Where(value => !Emoji.IsSingle(value)).Should().BeEmpty();
        toned.Should().HaveCountGreaterThan(1000);
        toned.Where(value => !Emoji.IsSingle(value)).Should().BeEmpty();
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

        throw new InvalidOperationException("Repository root not found.");
    }
}
