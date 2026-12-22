// Publishes a desktop release (docs/00 D69): copies the package next to its signed manifest, ready for the web container's
// /desktop/ folder. The release key's private half stays with the owner (never in the repository).
//   dotnet run --project tools/DesktopRelease -- --package BlueChat.zip --version 1.1.0 --base-url https://chat.example.com/desktop/
//       --key %APPDATA%\BlueChat-release\release-key.private.pem --out deploy/desktop [--platform windows-x64] [--setup BlueChat-setup.exe]
using System.Globalization;
using System.Security.Cryptography;
using BlueChat.Desktop.Core;

var opts = args.Select((v, i) => (v, i)).Where(x => x.v.StartsWith("--", StringComparison.Ordinal))
    .ToDictionary(x => x.v[2..], x => x.i + 1 < args.Length ? args[x.i + 1] : "");
string Required(string name) => opts.TryGetValue(name, out var v) && v.Length > 0 ? v
    : throw new ArgumentException($"--{name} is required (see the first lines of tools/DesktopRelease/Program.cs).");

var package = Required("package");
var version = Version.Parse(Required("version")).ToString();
var baseUrl = Required("base-url").TrimEnd('/') + "/";
var platform = opts.GetValueOrDefault("platform", "windows-x64");
var output = Required("out");
using var key = ECDsa.Create();
key.ImportFromPem(File.ReadAllText(Required("key")));
if (!baseUrl.StartsWith("https://", StringComparison.Ordinal))
{
    throw new ArgumentException("--base-url must be https (the apps refuse anything else).");
}

Directory.CreateDirectory(output);
var name = $"BlueChat-{version}-{platform}.zip";
var target = Path.Combine(output, name);
File.Copy(package, target, overwrite: true);
await using var stream = File.OpenRead(target);
var sha256 = Convert.ToHexString(await SHA256.HashDataAsync(stream)).ToLowerInvariant();
var manifest = new UpdateManifest(UpdateManifest.ProductName, platform, version, baseUrl + name, sha256, new FileInfo(target).Length);
manifest = manifest with { Signature = UpdateVerifier.Sign(manifest, key) };
if (opts.TryGetValue("setup", out var setup) && setup.Length > 0)
{
    var setupName = $"BlueChat-{version}-setup.exe";
    File.Copy(setup, Path.Combine(output, setupName), overwrite: true);
    manifest = manifest with { Setup = baseUrl + setupName };
}

// The manifest checks with the key's public half before it is published.
using var publicKey = UpdateVerifier.PublicKeyFromPem(key.ExportSubjectPublicKeyInfoPem());
if (UpdateVerifier.Check(manifest, publicKey, platform, new Version(0, 0)) != UpdateCheck.Newer)
{
    throw new InvalidOperationException("The manifest does not verify.");
}

await File.WriteAllTextAsync(Path.Combine(output, $"{platform}.json"), manifest.ToJson());
Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{name}: {manifest.Size} bytes, sha256 {sha256}; {platform}.json signed."));
