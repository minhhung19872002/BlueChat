namespace BlueChat.Desktop.Core;

/// <summary>
/// <c>bluechat:</c> links (spec Phase 13, docs/00 D69): the desktop app registers the scheme and opens the matching page of
/// the web app. <c>bluechat://chat?c=…</c>, <c>bluechat://teams?team=…&amp;channel=…</c>, <c>bluechat://meet/123456789012</c>,
/// <c>bluechat://calendar</c>… map to the same path on the organisation's server; anything else opens the start page. The
/// host never navigates outside the configured server, whatever the link says.
/// </summary>
public static class DesktopLinks
{
    public const string Scheme = "bluechat";

    private static readonly HashSet<string> Apps = new(StringComparer.OrdinalIgnoreCase)
    {
        "activity", "chat", "teams", "calendar", "calls", "files", "apps", "events", "settings", "meet", "webinar", "recordings",
    };

    /// <summary>The server page for a <c>bluechat:</c> link, or null when the text is not one.</summary>
    public static Uri? ToServerUri(string link, Uri server)
    {
        if (!Uri.TryCreate(link.Trim(), UriKind.Absolute, out var uri) || !string.Equals(uri.Scheme, Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // bluechat://chat?c=… : the "host" is the app; bluechat:chat?c=… (no slashes) puts it in the path.
        var app = uri.Host.Length > 0 ? uri.Host : uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        var rest = uri.Host.Length > 0 ? uri.AbsolutePath.TrimEnd('/') : string.Join('/', uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Skip(1));
        if (!Apps.Contains(app))
        {
            return new Uri(server, "/");
        }

        var segments = rest.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(s => s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            .ToList();
        var path = "/" + app.ToLowerInvariant() + (segments.Count > 0 ? "/" + string.Join('/', segments) : "");
        var builder = new UriBuilder(server) { Path = path, Query = uri.Query.TrimStart('?'),
            // A meeting link's secret is in its fragment (T-1000): the page takes it and clears it.
            Fragment = path.StartsWith("/meet/", StringComparison.Ordinal) && uri.Fragment.StartsWith("#k=", StringComparison.Ordinal)
                && uri.Fragment[3..].All(char.IsAsciiLetterOrDigit) ? uri.Fragment[1..] : "",
        };
        return builder.Uri;
    }

    /// <summary>Whether a navigation stays in the app (same server); anything else opens in the default browser.</summary>
    public static bool IsInside(Uri target, Uri server) =>
        Uri.Compare(target, server, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;

    /// <summary>An empty window, for the page to draw into (T-984): it has no address, or <c>about:blank</c>.</summary>
    public static bool IsBlank(string? address) => string.IsNullOrEmpty(address) || address == "about:blank";

    /// <summary>
    /// A chat popped out on its own (T-351, T-450): the server's page with <c>popout=1</c>, which gets a window of its own instead of
    /// replacing the main window's page.
    /// </summary>
    public static bool IsPopOut(Uri target, Uri server) =>
        IsInside(target, server) && target.Query.TrimStart('?').Split('&').Any(part => part == "popout=1");
}
