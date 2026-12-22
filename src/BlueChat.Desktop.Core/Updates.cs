using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BlueChat.Desktop.Core;

/// <summary>
/// A release of the desktop app as the server announces it (docs/00 D69): <c>{"product":"bluechat-desktop","platform":
/// "windows-x64","version":"1.2.0","url":"…zip","sha256":"hex","size":123,"signature":"base64"}</c>. The signature is ECDSA
/// P-256 / SHA-256 (IEEE P1363) over the canonical text of every other field, made with the release key; the app carries
/// only the public key. Written on the .NET BCL (spec: own crypto code from .NET).
/// </summary>
public sealed record UpdateManifest(
    [property: JsonPropertyName("product")] string Product,
    [property: JsonPropertyName("platform")] string Platform,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("size")] long Size,
    [property: JsonPropertyName("signature")] string? Signature = null,
    // The installer a person downloads from the web app (T-904). Not signed: apps never read it, they update from Url alone.
    [property: JsonPropertyName("setup"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Setup = null)
{
    public const string ProductName = "bluechat-desktop";

    /// <summary>What is signed: one line per field, in a fixed order, so no JSON layout can change it.</summary>
    public string SignedText() => string.Join('\n', "bluechat-desktop-update/1", Product, Platform, Version, Url, Sha256.ToLowerInvariant(),
        Size.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public static UpdateManifest? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<UpdateManifest>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, Indented);

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
}

public enum UpdateCheck
{
    /// <summary>Signed by the release key, for this app and platform, newer than the running one.</summary>
    Newer,
    NotNewer,
    WrongProductOrPlatform,
    BadSignature,
    Malformed,
}

public static class UpdateVerifier
{
    public static string Sign(UpdateManifest manifest, ECDsa releaseKey) =>
        Convert.ToBase64String(releaseKey.SignData(Encoding.UTF8.GetBytes(manifest.SignedText()), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

    /// <summary>Whether to install this release: signature first, then that it is ours and newer.</summary>
    public static UpdateCheck Check(UpdateManifest manifest, ECDsa releasePublicKey, string platform, Version running)
    {
        if (manifest.Signature is null || !System.Version.TryParse(manifest.Version, out var offered) || manifest.Sha256.Length != 64
            || !manifest.Sha256.All(Uri.IsHexDigit) || manifest.Size <= 0 || !Uri.TryCreate(manifest.Url, UriKind.Absolute, out var url)
            || url.Scheme != Uri.UriSchemeHttps)
        {
            return UpdateCheck.Malformed;
        }

        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(manifest.Signature);
        }
        catch (FormatException)
        {
            return UpdateCheck.Malformed;
        }

        if (!releasePublicKey.VerifyData(Encoding.UTF8.GetBytes(manifest.SignedText()), signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
        {
            return UpdateCheck.BadSignature;
        }

        if (manifest.Product != UpdateManifest.ProductName || manifest.Platform != platform)
        {
            return UpdateCheck.WrongProductOrPlatform;
        }

        return Full(offered) > Full(running) ? UpdateCheck.Newer : UpdateCheck.NotNewer;
    }

    /// <summary>"2.0", "2.0.0" and the assembly's "2.0.0.0" are the same version.</summary>
    private static Version Full(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    /// <summary>The downloaded package is the signed one: size and SHA-256 as announced.</summary>
    public static async Task<bool> PackageMatchesAsync(Stream package, UpdateManifest manifest, CancellationToken ct)
    {
        if (package.CanSeek && package.Length != manifest.Size)
        {
            return false;
        }

        var hash = await SHA256.HashDataAsync(package, ct);
        return CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(manifest.Sha256));
    }

    public static ECDsa PublicKeyFromPem(string pem)
    {
        var key = ECDsa.Create();
        key.ImportFromPem(pem);
        if (key.KeySize != 256)
        {
            key.Dispose();
            throw new CryptographicException("The release key must be ECDSA P-256.");
        }

        return key;
    }
}
