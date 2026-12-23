namespace BlueChat.Desktop.Core;

/// <summary>
/// Opening the page again when it could not be reached (BUG-181): the app starts with Windows, often before the network does, and nobody
/// sees its hidden window to reload it.
/// </summary>
public static class PageRetry
{
    /// <summary>The network failed (no status) or the server is not up; what the server refused (4xx) is an answer and stays.</summary>
    public static bool Wanted(bool success, bool canceled, int httpStatus) => !success && !canceled && (httpStatus == 0 || httpStatus >= 500);

    /// <summary>How long to wait before a try: soon at first, then every half minute for as long as it takes.</summary>
    public static TimeSpan Wait(int triesSoFar) => TimeSpan.FromSeconds(triesSoFar switch { <= 0 => 3, 1 => 5, 2 => 10, 3 => 20, _ => 30 });

    /// <summary>
    /// The page to try: the one that failed when it is the server's own; the start page when it belonged to signing in, whose addresses
    /// work once only.
    /// </summary>
    public static Uri Target(Uri? failed, Uri server) =>
        failed is not null && DesktopLinks.IsInside(failed, server) && !failed.AbsolutePath.StartsWith("/auth/", StringComparison.OrdinalIgnoreCase)
            ? failed : new Uri(server, "/");
}
