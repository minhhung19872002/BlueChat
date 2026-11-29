using System.Reflection;
using System.Text.RegularExpressions;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Policies;
using BlueChat.Infrastructure.Storage;

namespace BlueChat.IntegrationTests;

/// <summary>Rules the spec asks to be enforced by scanning the source rather than by review.</summary>
public sealed partial class CodeScanTests
{
    /// <summary>Spec §12: every message write goes through <c>IMessageStore</c> (sequence, de-duplication, events); nothing else
    /// adds, changes or removes rows of chat.messages.</summary>
    [Fact]
    public void Only_the_message_store_writes_the_messages_table()
    {
        var offenders = SourceFiles()
            .Where(file => !file.EndsWith(Path.Combine("Chat", "MessageStore.cs"), StringComparison.Ordinal))
            .SelectMany(file => File.ReadLines(file).Select((line, index) => (file, line, number: index + 1)))
            .Where(item => MessageWrite().IsMatch(item.line))
            .Select(item => $"{Path.GetFileName(item.file)}:{item.number}: {item.line.Trim()}")
            .ToList();
        offenders.Should().BeEmpty();
    }

    /// <summary>Spec §11 and §15.2: "a saved switch does not mean anyone reads it" — every policy setting and every
    /// configuration key is read somewhere in the code (a member access).</summary>
    [Fact]
    public void Every_policy_setting_and_configuration_key_is_read_somewhere()
    {
        var code = SourceFiles().ToDictionary(file => file, File.ReadAllText);
        var unread = new[] { typeof(MessagingPolicySettings), typeof(BcSettings), typeof(S3Options) }
            .SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(property => (type, property)))
            // A declaration has no ".Name" form, so any match is a read (options.Endpoint, settings.FilesBucket, …).
            .Where(item => !code.Values.Any(source => source.Contains("." + item.property.Name, StringComparison.Ordinal)))
            .Select(item => $"{item.type.Name}.{item.property.Name}")
            .ToList();
        unread.Should().BeEmpty();
    }

    /// <summary>The scan itself must catch what it is meant to catch.</summary>
    [Theory]
    [InlineData("db.Messages.Add(message);", true)]
    [InlineData("await db.Messages.Where(m => m.Id == id).ExecuteUpdateAsync(u => u.SetProperty(m => m.BodyText, \"x\"), ct);", true)]
    [InlineData("db.Set<ChatMessage>().Remove(row);", true)]
    [InlineData("\"UPDATE chat.messages SET body_text = ''\"", true)]
    [InlineData("db.SavedMessages.Add(saved);", false)]
    [InlineData("var page = await db.Messages.AsNoTracking().Where(m => m.Sequence > after).ToListAsync(ct);", false)]
    public void The_message_write_pattern_finds_writes_and_ignores_reads(string line, bool write) =>
        MessageWrite().IsMatch(line).Should().Be(write);

    [GeneratedRegex(@"\bMessages\.(Add|AddRange|Remove|RemoveRange|Update|UpdateRange|Attach)\(|\bMessages\b.*\.Execute(Update|Delete)(Async)?\(|Set<ChatMessage>\(\)\.(Add|Remove|Update|Attach)|(INSERT\s+INTO|UPDATE|DELETE\s+FROM)\s+chat\.messages\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex MessageWrite();

    private static IEnumerable<string> SourceFiles() =>
        Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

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
