namespace BlueChat.Api.Web;

/// <summary>Paths as they go into the request log: the secret at the end of an incoming webhook's URL is replaced (BUG-078).</summary>
public static class LogRedaction
{
    private const string Hooks = "/api/v1/hooks/";

    public static string Path(string path)
    {
        if (!path.StartsWith(Hooks, StringComparison.OrdinalIgnoreCase))
        {
            return path;
        }

        // /api/v1/hooks/{id}/{secret}: the id stays (to find the hook), the secret does not.
        var rest = path[Hooks.Length..];
        var slash = rest.IndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? path : Hooks + rest[..slash] + "/***";
    }
}
