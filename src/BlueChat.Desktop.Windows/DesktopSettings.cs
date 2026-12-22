using System.Text.Json;

namespace BlueChat.Desktop.Windows;

/// <summary>The app's own settings in %APPDATA%\BlueChat\desktop.json: the organisation's server and the person's choices.</summary>
public sealed record DesktopSettings
{
    /// <summary>The web app's address, e.g. https://chat.example.com/ (asked on first start).</summary>
    public string? ServerUrl { get; init; }

    public bool StartWithWindows { get; init; } = true;

    /// <summary>The window stays above other windows (T-318), kept between starts.</summary>
    public bool KeepOnTop { get; init; }

    /// <summary>The global shortcut that turns the microphone on and off during a call (docs/00 D69).</summary>
    public string MuteShortcut { get; init; } = "Ctrl+Alt+M";

    /// <summary>The language chosen in the web app's Settings ("en", "vi"); null until one is chosen, which means English.</summary>
    public string? Language { get; init; }

    /// <summary>The window's zoom level other than 100% (T-694, <see cref="BlueChat.Desktop.Core.DesktopZoom"/>); null at 100%.</summary>
    public double? Zoom { get; init; }

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BlueChat");

    private static string FilePath => Path.Combine(Folder, "desktop.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static DesktopSettings Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<DesktopSettings>(File.ReadAllText(FilePath)) ?? new() : new();
        }
        catch (JsonException)
        {
            return new();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
    }

    /// <summary>Forgets every choice (the app is being uninstalled).</summary>
    public static void Delete()
    {
        if (File.Exists(FilePath))
        {
            File.Delete(FilePath);
        }
    }

    /// <summary>The server a release was made for (T-901): its package carries the address in server.txt, so a person who got the app from
    /// their organisation's web page is not asked for it. Null in a build without one.</summary>
    public static string? PackagedServer()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "server.txt");
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    /// <summary>The server as an absolute https URL (http only for localhost, to try the app against a dev server).</summary>
    public static Uri? ParseServer(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !Uri.TryCreate(text.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri))
        {
            return null;
        }

        return uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback) ? uri : null;
    }
}
