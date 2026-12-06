using System.IO.Compression;
using System.Security.Cryptography;

namespace BlueChat.Desktop.Core;

/// <summary>
/// Fetches a release announced by the server and installs it beside the running copy (docs/00 D69): the manifest must
/// verify (<see cref="UpdateVerifier"/>), the download must match its size and SHA-256, and only then is it unpacked, into
/// <c>{apps}/{version}</c> through a staging folder, and <c>current.txt</c> names it. Nothing else is ever unpacked or run.
/// </summary>
public static class UpdateInstaller
{
    public const string CurrentFile = "current.txt";

    public static async Task<string?> InstallAsync(HttpClient http, Uri manifestUrl, ECDsa releaseKey, string platform, Version running,
        string appsFolder, string executable, CancellationToken ct)
    {
        using var response = await http.GetAsync(manifestUrl, ct);
        if (!response.IsSuccessStatusCode || UpdateManifest.Parse(await response.Content.ReadAsStringAsync(ct)) is not { } manifest
            || UpdateVerifier.Check(manifest, releaseKey, platform, running) != UpdateCheck.Newer)
        {
            return null;
        }

        Directory.CreateDirectory(appsFolder);
        // One spelling per version ("01.2.0" and "1.2.0" are the same folder), the one the start reads back.
        var version = Version.Parse(manifest.Version).ToString();
        var target = Path.Combine(appsFolder, version);
        if (!File.Exists(Path.Combine(target, executable)))
        {
            var package = Path.Combine(Path.GetTempPath(), $"bluechat-update-{Guid.NewGuid():N}.zip");
            try
            {
                await using (var file = File.Create(package))
                {
                    using var download = await http.GetAsync(manifest.Url, HttpCompletionOption.ResponseHeadersRead, ct);
                    if (!download.IsSuccessStatusCode)
                    {
                        return null;
                    }

                    // Never more than announced: a server cannot fill the disk (the hash check comes after).
                    await using var body = await download.Content.ReadAsStreamAsync(ct);
                    var buffer = new byte[81920];
                    long total = 0;
                    int read;
                    while ((read = await body.ReadAsync(buffer, ct)) > 0)
                    {
                        total += read;
                        if (total > manifest.Size)
                        {
                            return null;
                        }

                        await file.WriteAsync(buffer.AsMemory(0, read), ct);
                    }
                }

                await using (var check = File.OpenRead(package))
                {
                    if (!await UpdateVerifier.PackageMatchesAsync(check, manifest, ct))
                    {
                        return null; // not what was signed: never unpacked
                    }
                }

                var staging = target + ".partial";
                if (Directory.Exists(staging))
                {
                    Directory.Delete(staging, recursive: true);
                }

                ZipFile.ExtractToDirectory(package, staging);
                if (!File.Exists(Path.Combine(staging, executable)))
                {
                    Directory.Delete(staging, recursive: true);
                    return null;
                }

                if (Directory.Exists(target))
                {
                    Directory.Delete(target, recursive: true);
                }

                Directory.Move(staging, target);
            }
            finally
            {
                File.Delete(package);
            }
        }

        await File.WriteAllTextAsync(Path.Combine(appsFolder, CurrentFile), version, ct);
        return version;
    }
}
