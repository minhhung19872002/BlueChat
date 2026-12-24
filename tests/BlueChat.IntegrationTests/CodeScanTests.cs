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
        // Whole files without comments and with line breaks folded, so a chain split over lines is still one call.
        var offenders = SourceFiles()
            .Where(file => !file.EndsWith(Path.Combine("Chat", "MessageStore.cs"), StringComparison.Ordinal)
                && !file.EndsWith(Path.Combine("BlueChat.Domain", "Entities.cs"), StringComparison.Ordinal))
            .SelectMany(file => MessageWrite().Matches(Folded(File.ReadAllText(file))).Select(match => $"{Path.GetFileName(file)}: {match.Value}"))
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
            // A declaration has no ".Name" form, so a member access is a read (options.Endpoint, settings.FilesBucket, …). Whole
            // words only (ReadReceipts is not read by ReadReceiptsEnabled) and never inside comments.
            .Where(item => !code.Values.Any(source => Regex.IsMatch(Folded(source), $@"\.{item.property.Name}\b")))
            .Select(item => $"{item.type.Name}.{item.property.Name}")
            .ToList();
        unread.Should().BeEmpty();
    }

    /// <summary>BUG-216: PostgreSQL refuses a required column without a default on a table that has rows, so an upgrade that passes on an
    /// empty database stops an installation in use.</summary>
    [Fact]
    public void Migrations_add_required_columns_with_a_default()
    {
        var offenders = Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "src", "BlueChat.Infrastructure", "Persistence", "Migrations"), "*.cs")
            .Where(path => !path.EndsWith(".Designer.cs", StringComparison.Ordinal))
            .SelectMany(path => Regex.Matches(File.ReadAllText(path).Split("protected override void Down")[0], @"AddColumn<.+?>\(.*?\);", RegexOptions.Singleline)
                .Where(match => match.Value.Contains("nullable: false", StringComparison.Ordinal) && !match.Value.Contains("defaultValue", StringComparison.Ordinal))
                .Select(match => $"{Path.GetFileName(path)}: {Regex.Match(match.Value, "name: \"(\\w+)\"").Groups[1].Value}"))
            .ToList();
        offenders.Should().BeEmpty();
    }

    /// <summary>BUG-060: <c>ChannelFor(user)</c> is the user's SHARD channel (64 shards), so a test subscribing to it also
    /// receives other users' events; every such handler must check the event's UserId.</summary>
    [Fact]
    public void Tests_listening_on_a_shard_channel_filter_by_user()
    {
        var offenders = new List<string>();
        foreach (var path in Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "tests"), "*.cs", SearchOption.AllDirectories)
                     .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                    && !path.EndsWith(nameof(CodeScanTests) + ".cs", StringComparison.Ordinal)))
        {
            var lines = File.ReadAllLines(path);
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].Contains("SubscribeAsync(", StringComparison.Ordinal) && lines[i].Contains("UserEventPublisher.ChannelFor(", StringComparison.Ordinal)
                    && !lines.Skip(i).Take(8).Any(line => line.Contains(".UserId", StringComparison.Ordinal)))
                {
                    offenders.Add($"{Path.GetFileName(path)}:{i + 1}");
                }
            }
        }

        offenders.Should().BeEmpty();
    }

    /// <summary>Spec §12 "acceptance by the parity table": every test a row of docs/doi-chieu-teams.md points to still exists
    /// (a class, a class and the start of a test name ending in "…", or a web test file), and a row marked Xong has one.</summary>
    [Fact]
    public void Tests_named_in_the_parity_table_exist()
    {
        var root = RepositoryRoot();
        var testCode = string.Join("\n", Directory.EnumerateFiles(Path.Combine(root, "tests"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(File.ReadAllText));
        var webTests = Directory.EnumerateFiles(Path.Combine(root, "web"), "*.*", SearchOption.AllDirectories)
            .Where(path => !path.Contains("node_modules", StringComparison.Ordinal))
            .Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (var row in File.ReadLines(Path.Combine(root, "docs", "doi-chieu-teams.md")).Where(line => line.StartsWith("| T-", StringComparison.Ordinal)))
        {
            var cells = row.Split('|');
            var id = cells[1].Trim();
            var status = cells.Length > 6 ? cells[6].Trim() : "";
            var tests = cells.Length > 8 ? cells[8] : "";
            if (status.StartsWith("Xong", StringComparison.Ordinal) && !tests.Contains('`'))
            {
                problems.Add($"{id}: marked Xong without a test");
            }

            foreach (Match reference in Regex.Matches(tests, "`([^`]+)`"))
            {
                var name = reference.Groups[1].Value;
                var found = name switch
                {
                    // "tests/phase0/web-meeting-lab.mjs": a browser script in the repository.
                    _ when name.StartsWith("tests/", StringComparison.Ordinal) => File.Exists(Path.Combine(root, name)),
                    _ when name.EndsWith(".tsx", StringComparison.Ordinal) || name.EndsWith(".ts", StringComparison.Ordinal) => webTests.Contains(name),
                    // "…Two_workers…": a test name in the class named just before it in the same cell.
                    _ when name.StartsWith('…') => testCode.Contains(name.Trim('…'), StringComparison.Ordinal),
                    // "LinkPreview*Tests": any class matching the pattern.
                    _ when name.Contains('*') => Regex.IsMatch(testCode, $@"class\s+{name.Replace("*", @"\w*")}\b"),
                    _ when name.Contains('.') => testCode.Contains($"class {name.Split('.')[0]}", StringComparison.Ordinal)
                        && testCode.Contains(" " + name.Split('.', 2)[1].TrimEnd('…'), StringComparison.Ordinal),
                    _ when char.IsUpper(name[0]) && !name.Contains(' ') => testCode.Contains($"class {name}", StringComparison.Ordinal),
                    // Plain words: the title of a web test.
                    _ => Directory.EnumerateFiles(Path.Combine(root, "web", "src"), "*.test.ts*", SearchOption.AllDirectories)
                        .Any(file => File.ReadAllText(file).Contains(name.TrimEnd('…'), StringComparison.Ordinal)),
                };
                if (!found)
                {
                    problems.Add($"{id}: {name}");
                }
            }
        }

        problems.Should().BeEmpty();
    }

    /// <summary>No source or document carries invisible control characters (a NUL once made git treat a test as binary,
    /// BUG-026); escapes such as \0 or \u0000 are written as text.</summary>
    [Fact]
    public void No_text_file_contains_control_characters()
    {
        var root = RepositoryRoot();
        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".cs", ".ts", ".tsx", ".md", ".py", ".json", ".css", ".html", ".sh" };
        var offenders = new[] { "src", "tests", "docs", "scripts", Path.Combine("web", "src"), Path.Combine("web", "e2e"), Path.Combine("web", "preview") }
            .Select(folder => Path.Combine(root, folder))
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            .Where(path => extensions.Contains(Path.GetExtension(path))
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains("node_modules", StringComparison.Ordinal)
                // Log files of a host-run process (git-ignored "logs/"): not source, and locked while it runs.
                && !path.Contains($"{Path.DirectorySeparatorChar}logs{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path => File.ReadAllBytes(path).Any(value => value < 0x20 && value is not ((byte)'\t' or (byte)'\n' or (byte)'\r')))
            .Select(path => Path.GetRelativePath(root, path))
            .ToList();
        offenders.Should().BeEmpty();
    }

    /// <summary>The scan itself must catch what it is meant to catch.</summary>
    [Theory]
    [InlineData("db.Messages.Add(message);", true)]
    [InlineData("await db.Messages.Where(m => m.Id == id).ExecuteUpdateAsync(u => u.SetProperty(m => m.BodyText, \"x\"), ct);", true)]
    [InlineData("db.Set<ChatMessage>().Remove(row);", true)]
    [InlineData("\"UPDATE chat.messages SET body_text = ''\"", true)]
    [InlineData("await db.Messages\n            .Where(m => m.ConversationId == id)\n            .ExecuteDeleteAsync(ct);", true)]
    [InlineData("db.Add(new ChatMessage { BodyText = \"x\" });", true)]
    [InlineData("// db.Messages.Add(message) is not allowed here", false)]
    [InlineData("await db.Set<ChatMessage>().Where(m => m.Id == id).ExecuteDeleteAsync(ct);", true)]
    [InlineData("db.SavedMessages.Add(saved);", false)]
    [InlineData("var page = await db.Messages.AsNoTracking().Where(m => m.Sequence > after).ToListAsync(ct);", false)]
    public void The_message_write_pattern_finds_writes_and_ignores_reads(string line, bool write) =>
        MessageWrite().IsMatch(Folded(line)).Should().Be(write);

    [GeneratedRegex(@"\bMessages\.(Add|AddRange|Remove|RemoveRange|Update|UpdateRange|Attach)\(|\bMessages\b[^;]*?\.Execute(Update|Delete)(Async)?\(|Set<ChatMessage>\(\)\.(Add|Remove|Update|Attach)|Set<ChatMessage>\(\)[^;]*?\.Execute(Update|Delete)(Async)?\(|\bnew\s+ChatMessage\b|(INSERT\s+INTO|UPDATE|DELETE\s+FROM)\s+chat\.messages\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex MessageWrite();

    /// <summary>Source without comments, with each line break and the indentation after it removed.</summary>
    private static string Folded(string source)
    {
        var withoutComments = Regex.Replace(source, @"/\*.*?\*/|//[^\n]*", "", RegexOptions.Singleline);
        return Regex.Replace(withoutComments, @"\r?\n\s*", "");
    }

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
