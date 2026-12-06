using System.Reflection;
using System.Security.Cryptography;
using BlueChat.Desktop.Core;

namespace BlueChat.Desktop.Windows;

/// <summary>
/// Self-updates (spec Phase 13, docs/00 D69). Every few hours the app reads <c>{server}/desktop/windows-x64.json</c>; a release
/// signed with the release key (its public half is built into the app), newer than this one, is downloaded, its size and
/// SHA-256 checked, and unpacked beside the running copy under %LOCALAPPDATA%\BlueChat\app\{version}. The next start runs
/// the newest copy (<see cref="RunNewestCopy"/>). Nothing unsigned or changed is ever run.
/// </summary>
internal sealed class Updater(Uri server, HttpClient http)
{
    public const string Platform = "windows-x64";

    public static Version Current => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0);

    public static string AppsFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlueChat", "app");

    private static string CurrentFile => Path.Combine(AppsFolder, UpdateInstaller.CurrentFile);

    /// <summary>A newer copy was installed and starts with the next launch.</summary>
    public string? Ready { get; private set; }

    public async Task<string?> CheckAsync(CancellationToken ct)
    {
        using var key = ReleaseKey();
        var version = await UpdateInstaller.InstallAsync(http, new Uri(server, $"desktop/{Platform}.json"), key, Platform, Current, AppsFolder,
            "BlueChat.exe", ct);
        Ready = version ?? Ready;
        return version;
    }

    private static ECDsa ReleaseKey()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("release-key.pem")
            ?? throw new InvalidOperationException("The release key is missing from the build.");
        using var reader = new StreamReader(stream);
        return UpdateVerifier.PublicKeyFromPem(reader.ReadToEnd());
    }

    /// <summary>
    /// At start: when an update installed a newer copy than this one, start it instead (with the same arguments) and say so.
    /// Older copies beyond the newest two are removed.
    /// </summary>
    public static bool RunNewestCopy(string[] args)
    {
        if (!File.Exists(CurrentFile) || !Version.TryParse(File.ReadAllText(CurrentFile).Trim(), out var newest) || newest <= Current)
        {
            return false;
        }

        var exe = Path.Combine(AppsFolder, newest.ToString(), "BlueChat.exe");
        if (!File.Exists(exe) || string.Equals(Path.GetFullPath(exe), Path.GetFullPath(WindowsIntegration.Executable), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var start = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        System.Diagnostics.Process.Start(start)?.Dispose();
        return true;
    }

    public static void RemoveOldCopies()
    {
        if (!Directory.Exists(AppsFolder))
        {
            return;
        }

        var running = Path.GetFullPath(Path.GetDirectoryName(WindowsIntegration.Executable)!);
        var old = Directory.GetDirectories(AppsFolder)
            .Select(d => (Dir: d, Ok: Version.TryParse(Path.GetFileName(d), out var v), Version: v))
            .Where(x => x.Ok).OrderByDescending(x => x.Version).Skip(2)
            .Where(x => !string.Equals(Path.GetFullPath(x.Dir), running, StringComparison.OrdinalIgnoreCase));
        foreach (var (dir, _, _) in old)
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
                // Still in use; next time.
            }
        }
    }
}
